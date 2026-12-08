using System.Net;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

// What the log of the proxy says about its upstream servers at the start, before any request of a client
public class UpstreamCheckTests
{
    [Test]
    public async Task A_server_that_answers_is_reachable_whatever_it_answers()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        await LineAsync(proxy, "Upstream 'main' is reachable");

        var check = upstream.Checks.Single();
        Assert.That(check.Method + " " + check.PathAndQuery, Is.EqualTo("HEAD /fhir"));
        Assert.That(check.Headers["User-Agent"], Does.StartWith("fhir-cors-proxy/"));
        Assert.That(upstream.Requests, Is.Empty);
        Assert.That(proxy.Log.Lines, Has.None.Contains("Warning"));
    }

    [Test]
    public async Task A_server_reported_down_by_its_gateway_is_a_warning()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.CheckStatus = (int)HttpStatusCode.ServiceUnavailable;
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        await LineAsync(proxy, "Upstream 'main' is reachable and answers 503");
    }

    [Test]
    public async Task A_server_that_is_down_is_named_and_the_proxy_starts()
    {
        await using var proxy = new ProxyHost(("Upstreams:lab:Address", "http://127.0.0.1:1/fhir"));

        await LineAsync(proxy, "Upstream 'lab' cannot be reached at the start");

        using var health = await proxy.Client.GetAsync(new Uri("/healthz", UriKind.Relative));
        Assert.That(health.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(proxy.Log.Lines, Has.None.Contains("   at "));
    }

    private static async Task LineAsync(ProxyHost proxy, string expected)
    {
        for (var attempt = 0; attempt < 150 && !proxy.Log.Lines.Any(line => line.Contains(expected, StringComparison.Ordinal)); attempt++)
        {
            await Task.Delay(100);
        }

        Assert.That(proxy.Log.Lines, Has.Some.Contains(expected));
    }
}
