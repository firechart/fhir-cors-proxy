using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

// The errors of the proxy itself: an OperationOutcome, a header that names them, and a log without the request
public class ErrorTests
{
    private const string Marker = "Zq7marker";
    private const string Header = "X-Cors-Proxy-Error";

    [Test]
    public async Task An_unknown_upstream_is_not_found()
    {
        await using var proxy = new ProxyHost();

        using var json = await SendAsync(proxy, "/nowhere/Patient", "application/fhir+json");
        using var xml = await SendAsync(proxy, "/nowhere/Patient", "application/fhir+xml");
        using var root = await SendAsync(proxy, "/", "*/*");

        Assert.That(json.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(json.Headers.GetValues(Header), Is.EqualTo(new[] { "unknown-upstream" }));
        Assert.That(json.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/fhir+json"));
        Assert.That(await json.Content.ReadAsStringAsync(), Does.StartWith("""{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"not-found","""));
        Assert.That(json.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { ProxyHost.AllowedOrigin }), "the page may read the error");

        Assert.That(xml.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/fhir+xml"));
        Assert.That(await xml.Content.ReadAsStringAsync(), Does.StartWith("""<OperationOutcome xmlns="http://hl7.org/fhir"><issue><severity value="error"/><code value="not-found"/>"""));
        Assert.That(root.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task An_upstream_server_that_is_down_is_a_bad_gateway()
    {
        await using var proxy = new ProxyHost(("Upstreams:down:Address", $"http://127.0.0.1:{FreePort()}/fhir"));

        using var response = await SendAsync(proxy, $"/down/Patient/{Marker}?name={Marker}", "application/fhir+json");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(response.Headers.GetValues(Header), Is.EqualTo(new[] { "upstream-unreachable" }));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("\"code\":\"transient\"").And.Contain("'down'").And.Not.Contain("127.0.0.1"));
        Assert.That(proxy.Log.Lines, Has.Some.Contains("Upstream 'down' failed").And.Contains("ConnectionRefused"));
        Assert.That(proxy.Log.Lines, Has.None.Contains(Marker));
        Assert.That(proxy.Log.Lines, Has.None.Contains("   at "), "one line of the proxy, no stack trace of the forwarder");
    }

    [Test]
    public async Task An_upstream_server_that_is_silent_is_a_timeout()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) => Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
        await using var proxy = new ProxyHost(ProxyHost.Upstream("slow", upstream), ("Upstreams:slow:Timeout", "00:00:01"));

        using var response = await SendAsync(proxy, $"/slow/Patient?name={Marker}", "application/fhir+json");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.GatewayTimeout));
        Assert.That(response.Headers.GetValues(Header), Is.EqualTo(new[] { "upstream-timeout" }));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("\"code\":\"timeout\""));
        Assert.That(proxy.Log.Lines, Has.Some.Contains("Upstream 'slow' failed"));
        Assert.That(proxy.Log.Lines, Has.None.Contains(Marker));
    }

    // The timeout is one of silence: an answer that keeps coming is not cut
    [Test]
    public async Task An_answer_that_keeps_coming_outlives_the_timeout()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = async (context, _) =>
        {
            context.Response.ContentType = "application/x-ndjson";
            for (var i = 0; i < 6; i++)
            {
                await context.Response.WriteAsync(new string('x', 400) + "\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(TimeSpan.FromMilliseconds(500), context.RequestAborted);
            }
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("slow", upstream), ("Upstreams:slow:Timeout", "00:00:02"));

        var body = await proxy.Client.GetStringAsync(new Uri("/slow/$export", UriKind.Relative));

        Assert.That(body, Has.Length.EqualTo(6 * 401));
    }

    [Test]
    public async Task An_answer_that_breaks_off_is_cut_and_logged_without_the_request()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = async (context, _) =>
        {
            context.Response.ContentType = "application/fhir+json";
            context.Response.ContentLength = 100_000;
            await context.Response.WriteAsync(new string('x', 5000), context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            context.Abort();
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        Assert.That(
            async () => await proxy.Client.GetStringAsync(new Uri($"/main/Patient?name={Marker}", UriKind.Relative)),
            Throws.InstanceOf<HttpRequestException>().Or.InstanceOf<IOException>());

        Assert.That(() => proxy.Log.Lines, Has.Some.Contains("Upstream 'main' failed").After(5000, 50));
        Assert.That(proxy.Log.Lines, Has.None.Contains(Marker));
    }

    private static Task<HttpResponseMessage> SendAsync(ProxyHost proxy, string address, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, UriKind.Relative));
        request.Headers.Add("Origin", ProxyHost.AllowedOrigin);
        request.Headers.Add("Accept", accept);
        request.Headers.Add("X-Test", Marker);
        return proxy.Client.SendAsync(request);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
