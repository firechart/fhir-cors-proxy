using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

// The log sent to a collector by OTLP over HTTP: off until an installation switches it on
public class OpenTelemetryTests
{
    private const string Marker = "Zq7marker";

    [Test]
    public async Task Nothing_is_sent_to_a_collector_by_default()
    {
        await using var collector = await FakeUpstream.StartAsync();

        await RunAsync(("Serilog:WriteTo:OpenTelemetry:Args:endpoint", collector.Origin));

        Assert.That(collector.Requests, Is.Empty);
    }

    [Test]
    public async Task A_collector_switched_on_gets_the_log_and_nothing_of_a_request()
    {
        await using var collector = await FakeUpstream.StartAsync();

        await RunAsync(
            ("Serilog:WriteTo:OpenTelemetry:Enabled", "true"),
            ("Serilog:WriteTo:OpenTelemetry:Args:headers:X-Collector-Token", "token-1"),
            ("Serilog:WriteTo:OpenTelemetry:Args:endpoint", collector.Origin));

        // The sink sends in batches: the failure comes with a later one than the start
        var log = "";
        for (var attempt = 0; attempt < 100 && !log.Contains("Upstream 'main' failed", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(100);
            log = string.Concat(collector.Requests.Select(request => request.Body));
        }

        Assert.That(collector.Requests.Select(request => request.Method + " " + request.PathAndQuery), Is.All.EqualTo("POST /v1/logs"));
        Assert.That(collector.Requests.Select(request => request.Headers["X-Collector-Token"]), Is.All.EqualTo("token-1"));
        Assert.That(log, Does.Contain("fhir-cors-proxy"));
        Assert.That(log, Does.Contain("Serving at"));
        Assert.That(log, Does.Contain("Upstream 'main' failed"));
        Assert.That(log, Does.Not.Contain(Marker));
    }

    // A request to an upstream server that is down: the proxy logs the failure
    private static async Task RunAsync(params (string Key, string Value)[] settings)
    {
        await using var proxy = new ProxyHost([("Upstreams:main:Address", "http://127.0.0.1:1/fhir"), .. settings]);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/main/Patient?name={Marker}", UriKind.Relative));
        request.Headers.Add("X-Test", Marker);
        using var response = await proxy.Client.SendAsync(request);
    }
}
