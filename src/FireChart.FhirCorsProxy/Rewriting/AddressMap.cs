using System.Buffers;
using System.Text;

namespace FireChart.FhirCorsProxy.Rewriting;

// Which address becomes which, in every form an address takes in a text: plain, with the slashes of JSON escaped, percent-encoded
internal sealed class AddressMap
{
    // An address is followed by at most an encoded character that decides whether it ended
    public const int Lookahead = 3;

    public AddressMap(IEnumerable<KeyValuePair<string, string>> addresses)
    {
        Rules =
        [
            .. addresses.SelectMany(pair => new[]
                         {
                             new Rule(Bytes(pair.Key), Bytes(pair.Value), IsEncoded: false),
                             new Rule(Bytes(Escaped(pair.Key)), Bytes(Escaped(pair.Value)), IsEncoded: false),
                             new Rule(Bytes(Uri.EscapeDataString(pair.Key)), Bytes(Uri.EscapeDataString(pair.Value)), IsEncoded: true)
                         })
                        .OrderByDescending(rule => rule.From.Length)
        ];
        Hold = Rules.Count == 0 ? 0 : Rules[0].From.Length + Lookahead;
    }

    // The longest first: an address under another one is found before it
    public IReadOnlyList<Rule> Rules { get; }

    // How much of the end of a part is kept back until the next part comes
    public int Hold { get; }

    public string Rewrite(string text)
    {
        if (Rules.Count == 0 || !text.Contains("http", StringComparison.Ordinal))
        {
            return text;
        }

        var output = new ArrayBufferWriter<byte>(text.Length + 64);
        new AddressRewriter(this).Write(Encoding.UTF8.GetBytes(text), output, isLast: true);
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    public byte[] Rewrite(ReadOnlySpan<byte> text)
    {
        var output = new ArrayBufferWriter<byte>(text.Length + 64);
        new AddressRewriter(this).Write(text, output, isLast: true);
        return output.WrittenSpan.ToArray();
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Escaped(string address) => address.Replace("/", "\\/", StringComparison.Ordinal);

    internal sealed record Rule(byte[] From, byte[] To, bool IsEncoded);
}
