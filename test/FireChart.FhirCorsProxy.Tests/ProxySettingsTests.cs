using FireChart.FhirCorsProxy.Settings;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class ProxySettingsTests
{
    [Test]
    public void A_configuration_is_read()
    {
        var settings = Read(
            ("PublicAddress", "https://proxy.clinic.org/"),
            ("AllowedOrigins:0", "https://app.clinic.org/"),
            ("Timeout", "00:10:00"),
            ("Upstreams:main:Address", "https://fhir.clinic.local/fhir/"),
            ("Upstreams:lab", "http://lab.clinic.local/r4"),
            ("Upstreams:/", "https://root.clinic.local/fhir"),
            ("Upstreams:lab-slow:Address", "http://slow.clinic.local"),
            ("Upstreams:lab-slow:Timeout", "00:00:00"),
            ("Upstreams:pinned:Address", "https://pinned.clinic.local"),
            ("Upstreams:pinned:CertificateSha256", "3a:5f:" + new string('0', 60)));

        Assert.That(settings.PublicAddress, Is.EqualTo("https://proxy.clinic.org"));
        Assert.That(settings.PublicAddressOf("main"), Is.EqualTo("https://proxy.clinic.org/main"));
        Assert.That(settings.PublicAddressOf("/"), Is.EqualTo("https://proxy.clinic.org"));
        Assert.That(settings.Allows("https://APP.clinic.org"), Is.True);
        Assert.That(settings.Allows("https://other.clinic.org"), Is.False);

        var upstreams = settings.Upstreams.ToDictionary(upstream => upstream.Name);
        Assert.That(upstreams["main"].Address, Is.EqualTo("https://fhir.clinic.local/fhir"));
        Assert.That(upstreams["main"].Timeout, Is.EqualTo(TimeSpan.FromMinutes(10)));
        Assert.That(upstreams["lab"].Address, Is.EqualTo("http://lab.clinic.local/r4"));
        Assert.That(upstreams["lab-slow"].Timeout, Is.EqualTo(Timeout.InfiniteTimeSpan));
        Assert.That(upstreams["pinned"].CertificateSha256, Is.EqualTo("3A5F" + new string('0', 60)));
    }

    [Test]
    public void Beside_a_server_at_the_root_no_server_is_named_metadata()
    {
        var error = Assert.Throws<ProxySettingsException>(() => Read(
            ("PublicAddress", "https://p"),
            ("Upstreams:/", "https://fhir.clinic.local/fhir"),
            ("Upstreams:Metadata", "https://other.clinic.local")));

        Assert.That(error!.Message, Does.Contain("Upstreams:Metadata: beside a server at the root"));
        Assert.DoesNotThrow(() => Read(("PublicAddress", "https://p"), ("Upstreams:metadata", "https://other.clinic.local")));
    }

    [Test]
    public void A_star_allows_every_origin()
    {
        var settings = Read(("PublicAddress", "https://p"), ("AllowedOrigins:0", "https://app.clinic.org"), ("AllowedOrigins:1", "*"));

        Assert.That(settings.AllowsAnyOrigin, Is.True);
        Assert.That(settings.Allows("https://other.clinic.org"), Is.True);
    }

    [TestCase("https://app.clinic.org", true)]
    [TestCase("https://APP-2.Clinic.org", true)]
    [TestCase("https://clinic.org", false, Description = "the domain itself is written beside the pattern")]
    [TestCase("https://a.b.clinic.org", false, Description = "one label")]
    [TestCase("http://app.clinic.org", false, Description = "the scheme as written")]
    [TestCase("https://app.clinic.org:8443", false, Description = "the port as written")]
    [TestCase("https://app.clinic.org.evil.example", false)]
    [TestCase("https://evil.example/.clinic.org", false)]
    [TestCase("https://evil.example#.clinic.org", false)]
    [TestCase("https://user@evil.example:x.clinic.org", false)]
    [TestCase("https://.clinic.org", false)]
    [TestCase("https://evilclinic.org", false)]
    public void A_star_in_place_of_the_first_label_allows_the_subdomains(string origin, bool allowed)
    {
        var settings = Read(("PublicAddress", "https://p"), ("AllowedOrigins:0", "https://*.clinic.org/"));

        Assert.That(settings.Allows(origin), Is.EqualTo(allowed));
        Assert.That(settings.AllowsAnyOrigin, Is.False);
    }

    [Test]
    public void A_pattern_with_a_port_allows_that_port_alone()
    {
        var settings = Read(("PublicAddress", "https://p"), ("AllowedOrigins:0", "http://*.clinic.local:5173"));

        Assert.That(settings.Allows("http://app.clinic.local:5173"), Is.True);
        Assert.That(settings.Allows("http://app.clinic.local"), Is.False);
        Assert.That(settings.Allows("http://app.clinic.local:51730"), Is.False);
    }

    [Test]
    public void Without_a_setting_the_timeout_is_five_minutes()
        => Assert.That(Read(("PublicAddress", "https://p"), ("Upstreams:main", "https://f")).Upstreams[0].Timeout, Is.EqualTo(TimeSpan.FromMinutes(5)));

    [Test]
    public void Nothing_configured_is_no_error()
        => Assert.That(Read().Upstreams, Is.Empty);

    [TestCase("Upstreams:main:Address", "fhir.clinic.local/fhir", "Upstreams:main:Address")]
    [TestCase("Upstreams:main:Address", "https://fhir.clinic.local/fhir?x=1", "Upstreams:main:Address")]
    [TestCase("Upstreams:main:Adress", "https://fhir.clinic.local", "Upstreams:main:Adress: an unknown setting")]
    [TestCase("Upstreams:healthz", "https://fhir.clinic.local", "Upstreams:healthz: the name")]
    [TestCase("Upstreams:ma in", "https://fhir.clinic.local", "Upstreams:ma in: the name")]
    [TestCase("Upstreams:main:Timeout", "soon", "Upstreams:main:Timeout")]
    [TestCase("Upstreams:main:Redirect", "yes", "Upstreams:main:Redirect")]
    [TestCase("Upstreams:main:CertificateSha256", "12345", "Upstreams:main:CertificateSha256")]
    [TestCase("Upstreams:main:CertificateAuthority", "no-such-file.pem", "Upstreams:main:CertificateAuthority")]
    [TestCase("AllowedOrigins:0", "https://app.*.clinic.org", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "https://*clinic.org", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "https://*.*.clinic.org", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "https://*.org", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "*://*.clinic.org", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "https://*.clinic.org:*", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "https://*.clinic.org/path", "is not a pattern")]
    [TestCase("AllowedOrigins:0", "https://app.clinic.org/path", "AllowedOrigins")]
    [TestCase("Timeout", "-00:00:01", "Timeout")]
    [TestCase("KeepAddresses:0", "/oauth/authorize", "KeepAddresses")]
    public void A_wrong_value_is_named(string key, string value, string expected)
    {
        var error = Assert.Throws<ProxySettingsException>(() => Read(
            ("PublicAddress", "https://proxy.clinic.org"),
            ("Upstreams:other", "https://other.clinic.local"),
            (key, value)));

        Assert.That(error!.Message, Does.Contain(expected));
    }

    [Test]
    public void Every_error_is_told_at_once()
    {
        var error = Assert.Throws<ProxySettingsException>(() => Read(
            ("Upstreams:a", "https://same.clinic.local"),
            ("Upstreams:b", "https://same.clinic.local/"),
            ("Upstreams:c:Address", "http://plain.clinic.local"),
            ("Upstreams:c:CertificateSha256", new string('A', 64)),
            ("Upstreams:d:Address", "https://d.clinic.local"),
            ("Upstreams:d:CertificateSha256", new string('A', 64)),
            ("Upstreams:d:CertificateAuthority", "ca.pem")));

        Assert.That(error!.Errors, Has.Some.Contains("'a', 'b' have the same address"));
        Assert.That(error.Errors, Has.Some.Contains("Upstreams:c: a certificate is set for an address without TLS"));
        Assert.That(error.Errors, Has.Some.Contains("Upstreams:d: CertificateAuthority and CertificateSha256 are both set"));
        Assert.That(error.Errors, Has.Some.Contains("PublicAddress"));
    }

    private static ProxySettings Read(params (string Key, string Value)[] values)
        => ProxySettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(value => value.Key, value => (string?)value.Value)).Build(),
            Path.GetTempPath());
}
