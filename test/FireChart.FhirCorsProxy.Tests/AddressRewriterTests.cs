using System.Buffers;
using System.Text;
using FireChart.FhirCorsProxy.Rewriting;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class AddressRewriterTests
{
    private static readonly AddressMap s_map = new(new Dictionary<string, string>
    {
        ["https://fhir.local/fhir"] = "https://proxy.test/main",
        ["https://fhir.local/fhir/big"] = "https://proxy.test/big",
        ["https://fhir.local/fhir/oauth/authorize"] = "https://fhir.local/fhir/oauth/authorize"
    });

    [TestCase("https://fhir.local/fhir/Patient/1", "https://proxy.test/main/Patient/1")]
    [TestCase("\"https://fhir.local/fhir\"", "\"https://proxy.test/main\"")]
    [TestCase("https://fhir.local/fhir", "https://proxy.test/main")]
    [TestCase("https://fhir.local/fhir?_count=1", "https://proxy.test/main?_count=1")]
    [TestCase("<a href='https://fhir.local/fhir/Patient'>", "<a href='https://proxy.test/main/Patient'>")]
    [TestCase("https:\\/\\/fhir.local\\/fhir\\/Patient", "https:\\/\\/proxy.test\\/main\\/Patient")]
    [TestCase("url=https%3A%2F%2Ffhir.local%2Ffhir%2FPatient%2F1&x", "url=https%3A%2F%2Fproxy.test%2Fmain%2FPatient%2F1&x")]
    [TestCase("url=https%3A%2F%2Ffhir.local%2Ffhir&x", "url=https%3A%2F%2Fproxy.test%2Fmain&x")]
    public void An_address_of_an_upstream_is_replaced(string text, string expected)
        => Assert.That(s_map.Rewrite(text), Is.EqualTo(expected));

    [TestCase("https://fhir.local/fhir2/Patient")]
    [TestCase("https://fhir.local/fhir.old/Patient")]
    [TestCase("https://fhir.local/fhir-test")]
    [TestCase("https://fhir.local/fhir%20x")]
    [TestCase("https://fhir.local/fhi")]
    [TestCase("https://fhir.local:8443/fhir")]
    [TestCase("url=https%3A%2F%2Ffhir.local%2Ffhir2")]
    [TestCase("url=https%3A%2F%2Ffhir.local%2Ffhir%2Dtest")]
    [TestCase("http://hl7.org/fhir/StructureDefinition/Patient")]
    [TestCase("http")]
    public void Another_address_that_begins_alike_stays(string text)
        => Assert.That(s_map.Rewrite(text), Is.EqualTo(text));

    [Test]
    public void The_longest_address_wins()
    {
        Assert.That(s_map.Rewrite("https://fhir.local/fhir/big/Patient"), Is.EqualTo("https://proxy.test/big/Patient"));
        Assert.That(s_map.Rewrite("https://fhir.local/fhir/bigger"), Is.EqualTo("https://proxy.test/main/bigger"));
    }

    [Test]
    public void An_address_to_keep_stays_and_its_neighbour_is_replaced()
    {
        Assert.That(s_map.Rewrite("https://fhir.local/fhir/oauth/authorize?x=1"), Is.EqualTo("https://fhir.local/fhir/oauth/authorize?x=1"));
        Assert.That(s_map.Rewrite("https://fhir.local/fhir/oauth/token"), Is.EqualTo("https://proxy.test/main/oauth/token"));
    }

    // However a text is cut into parts, the result is the one of the whole text
    [Test]
    public void A_text_in_parts_gives_the_same_as_the_whole([Values(1, 2, 3, 7, 22, 23, 24, 25, 26, 27, 64, 1000)] int partSize)
    {
        var text = Encoding.UTF8.GetBytes(Sample());
        var expected = s_map.Rewrite(text);

        var rewriter = new AddressRewriter(s_map);
        var output = new ArrayBufferWriter<byte>();
        for (var at = 0; at < text.Length; at += partSize)
        {
            rewriter.Write(text.AsSpan(at, Math.Min(partSize, text.Length - at)), output, isLast: false);
        }

        rewriter.Write([], output, isLast: true);

        Assert.That(Encoding.UTF8.GetString(output.WrittenSpan), Is.EqualTo(Encoding.UTF8.GetString(expected)));
    }

    [Test]
    public async Task A_stream_is_read_with_its_addresses_replaced([Values(1, 5, 4096)] int bufferSize)
    {
        var text = Sample();
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(text));
        await using var stream = new RewritingStream(source, s_map);

        using var result = new MemoryStream();
        var buffer = new byte[bufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            result.Write(buffer, 0, read);
        }

        Assert.That(Encoding.UTF8.GetString(result.ToArray()), Is.EqualTo(s_map.Rewrite(text)));
    }

    private static string Sample()
    {
        var text = new StringBuilder("{\"resourceType\":\"Bundle\",\"link\":[{\"url\":\"https://fhir.local/fhir?_getpages=1\"}],\"entry\":[");
        for (var i = 0; i < 40; i++)
        {
            text.Append("{\"fullUrl\":\"https://fhir.local/fhir/Patient/").Append(i)
                .Append("\",\"system\":\"http://loinc.org\",\"other\":\"https://fhir.local/fhir2/x\",\"big\":\"https:\\/\\/fhir.local\\/fhir\\/big\\/y\",")
                .Append("\"текст\":\"запись https://fhir.local/fhir\"},");
        }

        return text.Append("https://fhir.local/fhir").ToString();
    }
}
