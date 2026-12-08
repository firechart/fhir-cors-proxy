using System.Net;
using System.Net.Sockets;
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

    [Test]
    public async Task The_check_is_switched_off_by_the_configuration()
    {
        await using var proxy = new ProxyHost(("CheckPublicAddress", "false"), ("PublicAddress", "http://127.0.0.1:1"));

        using var health = await proxy.Client.GetAsync(new Uri("/healthz", UriKind.Relative));
        await Task.Delay(500);

        Assert.That(proxy.Log.Lines, Has.None.Contains("Public address"));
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
