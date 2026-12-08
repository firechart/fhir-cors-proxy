using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

// An upstream server whose certificate no system root knows: the one of a hospital
public class TlsTests
{
    private X509Certificate2 _authority = null!;
    private X509Certificate2 _server = null!;
    private string _authorityFile = "";

    [OneTimeSetUp]
    public void CreateCertificates()
    {
        var now = DateTimeOffset.UtcNow;

        using var authorityKey = RSA.Create(2048);
        var authority = new CertificateRequest("CN=Test Hospital CA", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        _authority = authority.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));

        using var serverKey = RSA.Create(2048);
        var server = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        server.CertificateExtensions.Add(names.Build());
        using var signed = server.Create(_authority, now.AddDays(-1), now.AddDays(1), [1, 2, 3, 4]);
        using var withKey = signed.CopyWithPrivateKey(serverKey);

        // Windows serves TLS only with a key it has stored
        _server = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);

        _authorityFile = Path.Combine(Path.GetTempPath(), $"fhir-cors-proxy-ca-{Guid.NewGuid():N}.pem");
        File.WriteAllText(_authorityFile, _authority.ExportCertificatePem());
    }

    [OneTimeTearDown]
    public void DeleteCertificates()
    {
        File.Delete(_authorityFile);
        _server.Dispose();
        _authority.Dispose();
    }

    [Test]
    public async Task The_authority_of_the_installation_is_trusted_for_its_upstream_server()
    {
        await using var upstream = await FakeUpstream.StartAsync(_server);
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream), ("Upstreams:main:CertificateAuthority", _authorityFile));

        using var response = await proxy.Client.GetAsync(new Uri("/main/Patient", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task A_pinned_certificate_is_trusted()
    {
        await using var upstream = await FakeUpstream.StartAsync(_server);
        var fingerprint = string.Join(':', Convert.ToHexString(_server.GetCertHash(HashAlgorithmName.SHA256)).Chunk(2).Select(pair => new string(pair)));
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream), ("Upstreams:main:CertificateSha256", fingerprint));

        using var response = await proxy.Client.GetAsync(new Uri("/main/Patient", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Without_a_setting_the_certificate_is_refused()
    {
        await using var upstream = await FakeUpstream.StartAsync(_server);
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        await AssertRefusedAsync(proxy, upstream, "/main/Patient");
    }

    [Test]
    public async Task Another_certificate_than_the_pinned_one_is_refused()
    {
        await using var upstream = await FakeUpstream.StartAsync(_server);
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream), ("Upstreams:main:CertificateSha256", new string('A', 64)));

        await AssertRefusedAsync(proxy, upstream, "/main/Patient");
    }

    // The authority of one upstream server says nothing about another
    [Test]
    public async Task The_authority_of_one_upstream_server_is_not_trusted_for_another()
    {
        await using var upstream = await FakeUpstream.StartAsync(_server);
        await using var proxy = new ProxyHost(
            ("Upstreams:trusted:Address", "https://127.0.0.1:1/other"),
            ("Upstreams:trusted:CertificateAuthority", _authorityFile),
            ProxyHost.Upstream("main", upstream));

        await AssertRefusedAsync(proxy, upstream, "/main/Patient");
    }

    private static async Task AssertRefusedAsync(ProxyHost proxy, FakeUpstream upstream, string address)
    {
        using var response = await proxy.Client.GetAsync(new Uri(address, UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(response.Headers.GetValues("X-Cors-Proxy-Error"), Is.EqualTo(new[] { "upstream-tls" }));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("\"code\":\"security\""));
        Assert.That(proxy.Log.Lines, Has.Some.Contains("Upstream 'main': the TLS certificate is refused"));
        Assert.That(upstream.Requests, Is.Empty);
    }
}
