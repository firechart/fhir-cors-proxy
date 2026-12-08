using FireChart.FhirCorsProxy.Forwarding;
using FireChart.FhirCorsProxy.Rewriting;
using FireChart.FhirCorsProxy.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class DefaultPortTests
{
    [TestCase("https://fhir.clinic.example/fhir", "https://fhir.clinic.example:443/fhir")]
    [TestCase("https://fhir.clinic.example:443/fhir", "https://fhir.clinic.example/fhir")]
    [TestCase("http://fhir.clinic.example", "http://fhir.clinic.example:80")]
    [TestCase("http://fhir.clinic.example:80", "http://fhir.clinic.example")]
    [TestCase("https://[::1]/fhir", "https://[::1]:443/fhir")]
    [TestCase("https://[::1]:443/fhir", "https://[::1]/fhir")]
    [TestCase("https://fhir.clinic.example:8443/fhir", null)]
    [TestCase("http://fhir.clinic.example:443", null)]
    public void An_address_is_written_with_the_default_port_or_without_it(string address, string? other)
        => Assert.That(DefaultPort.OtherForm(address), Is.EqualTo(other));

    // The server writes its links without the port the configuration names, and the application names the proxy its own way
    [TestCase("https://fhir.clinic.example:443/fhir", "https://proxy.clinic.example")]
    [TestCase("https://fhir.clinic.example/fhir", "https://proxy.clinic.example:443")]
    public void An_address_is_found_whichever_way_the_port_is_written(string configured, string publicAddress)
    {
        var settings = ProxySettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PublicAddress"] = publicAddress,
                ["Upstreams:main"] = configured,
                ["Upstreams:other"] = "https://other.clinic.example:8443"
            }).Build(),
            AppContext.BaseDirectory);
        using var upstreams = new Upstreams(settings, NullLoggerFactory.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(
                upstreams.ToProxy.Rewrite("""{"a":"https://fhir.clinic.example/fhir/Patient/1","b":"https://fhir.clinic.example:443/fhir?page=2","c":"https://fhir.clinic.example:4430/fhir"}"""),
                Is.EqualTo($$"""{"a":"{{publicAddress}}/main/Patient/1","b":"{{publicAddress}}/main?page=2","c":"https://fhir.clinic.example:4430/fhir"}"""));
            Assert.That(
                upstreams.ToUpstream.Rewrite("subject=https://proxy.clinic.example/main/Patient/1&other=https://proxy.clinic.example:443/main/Patient/2"),
                Is.EqualTo($"subject={configured}/Patient/1&other={configured}/Patient/2"));
            Assert.That(upstreams.ToProxy.Rewrite("https://other.clinic.example/x"), Is.EqualTo("https://other.clinic.example/x"));
        });
    }
}
