using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

// What the log of the proxy says about its own public address once it listens
public class PublicAddressCheckTests
{
    private static readonly (string Key, string Value) s_on = ("CheckPublicAddress", "true");

    [Test]
    public async Task An_address_that_leads_back_to_the_proxy_is_said_to_reach_it()
    {
        var port = FreePort();
        await using var proxy = new ProxyHost(port, s_on, ("PublicAddress", $"http://127.0.0.1:{port}"));

        await LineAsync(proxy, $"Public address http://127.0.0.1:{port} reaches this proxy");

        Assert.That(proxy.Log.Lines, Has.None.Contains("PublicAddressCheck Warning"));
    }

    [Test]
    public async Task An_address_answered_by_something_else_is_a_warning()
    {
        await using var other = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(s_on, ("PublicAddress", other.Origin));

        await LineAsync(proxy, $"Public address {other.Origin} is answered (");

        Assert.That(proxy.Log.Lines, Has.None.Contains("reaches this proxy"));
    }

    // Two proxies of one configuration behind a balancer: the answer of the other one is not this one's
    [Test]
    public async Task Another_instance_of_the_proxy_is_not_this_one()
    {
        var port = FreePort();
        await using var first = new ProxyHost(port, s_on, ("PublicAddress", $"http://127.0.0.1:{port}"));
        await using var second = new ProxyHost(s_on, ("PublicAddress", $"http://127.0.0.1:{port}"));

        await LineAsync(second, "is answered (200), but not by this proxy");
    }

    [Test]
    public async Task An_address_nobody_answers_is_a_warning_that_names_the_reason_and_the_proxy_runs()
    {
        await using var proxy = new ProxyHost(s_on, ("PublicAddress", "http://127.0.0.1:1"));

        await LineAsync(proxy, "Public address http://127.0.0.1:1 cannot be reached from the proxy itself: HttpRequestException < SocketException:ConnectionRefused");

        using var health = await proxy.Client.GetAsync(new Uri("/healthz", UriKind.Relative));
        Assert.That(health.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(proxy.Log.Lines, Has.None.Contains("   at "));
    }

    // A certificate of the clinic's own: the address is checked all the same, and the browsers are named
    [Test]
    public async Task A_certificate_of_an_unknown_authority_is_no_warning()
    {
        using var files = SelfSigned("localhost", DateTimeOffset.UtcNow.AddDays(30));
        var port = FreePort();
        await using var proxy = new ProxyHost([s_on, ("PublicAddress", $"https://localhost:{port}"), .. Https(port, files)]);

        await LineAsync(proxy, $"Public address https://localhost:{port} reaches this proxy. Its TLS certificate is of an authority the proxy does not know");

        Assert.That(proxy.Log.Lines, Has.None.Contains("PublicAddressCheck Warning"));
    }

    [Test]
    public async Task A_certificate_of_another_host_name_is_a_warning()
    {
        using var files = SelfSigned("other.test", DateTimeOffset.UtcNow.AddDays(30));
        var port = FreePort();
        await using var proxy = new ProxyHost([s_on, ("PublicAddress", $"https://localhost:{port}"), .. Https(port, files)]);

        await LineAsync(proxy, "reaches this proxy, but its TLS certificate is of another host name");
    }

    [Test]
    public async Task An_expired_certificate_is_a_warning()
    {
        using var files = SelfSigned("localhost", DateTimeOffset.UtcNow.AddDays(-1));
        var port = FreePort();
        await using var proxy = new ProxyHost([s_on, ("PublicAddress", $"https://localhost:{port}"), .. Https(port, files)]);

        await LineAsync(proxy, "reaches this proxy, but its TLS certificate is expired or not valid yet");
    }

    [Test]
    public async Task The_check_is_switched_off_by_the_configuration()
    {
        await using var proxy = new ProxyHost(("CheckPublicAddress", "false"), ("PublicAddress", "http://127.0.0.1:1"));

        using var health = await proxy.Client.GetAsync(new Uri("/healthz", UriKind.Relative));
        await Task.Delay(500);

        Assert.That(proxy.Log.Lines, Has.None.Contains("Public address"));
    }

    private static (string Key, string Value)[] Https(int port, CertificateFiles files) =>
    [
        ("Kestrel:Endpoints:Https:Url", $"https://localhost:{port}"),
        ("Kestrel:Endpoints:Https:Certificate:Path", files.Certificate),
        ("Kestrel:Endpoints:Https:Certificate:KeyPath", files.Key)
    ];

    private static CertificateFiles SelfSigned(string host, DateTimeOffset until)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(until.AddDays(-60), until);

        var folder = Directory.CreateTempSubdirectory("fhir-cors-proxy-tests").FullName;
        var files = new CertificateFiles(folder, Path.Combine(folder, "proxy.pem"), Path.Combine(folder, "proxy.key"));
        File.WriteAllText(files.Certificate, certificate.ExportCertificatePem());
        File.WriteAllText(files.Key, key.ExportPkcs8PrivateKeyPem());
        return files;
    }

    private sealed record CertificateFiles(string Folder, string Certificate, string Key) : IDisposable
    {
        public void Dispose() => Directory.Delete(Folder, true);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task LineAsync(ProxyHost proxy, string expected)
    {
        for (var attempt = 0; attempt < 200 && !proxy.Log.Lines.Any(line => line.Contains(expected, StringComparison.Ordinal)); attempt++)
        {
            await Task.Delay(100);
        }

        Assert.That(proxy.Log.Lines, Has.Some.Contains(expected));
    }
}
