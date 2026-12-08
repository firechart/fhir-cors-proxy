using System.Net;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class CorsTests
{
    [Test]
    public async Task An_allowed_origin_may_read_the_answer()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) =>
        {
            // A server with CORS of its own: its headers must not stand beside ours
            context.Response.Headers.AccessControlAllowOrigin = "*";
            context.Response.Headers.AccessControlAllowCredentials = "true";
            return FakeUpstream.JsonAsync(context, "{}");
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var response = await SendAsync(proxy, HttpMethod.Get, ProxyHost.AllowedOrigin);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { ProxyHost.AllowedOrigin }));
        Assert.That(response.Headers.GetValues("Access-Control-Expose-Headers"), Is.EqualTo(new[] { "*" }));
        Assert.That(response.Headers.Contains("Access-Control-Allow-Credentials"), Is.False);
        Assert.That(response.Headers.Vary, Does.Contain("Origin"));
        Assert.That(upstream.Requests.Single().Headers.ContainsKey("Origin"), Is.False, "the upstream server is not asked as by a browser");
    }

    [Test]
    public async Task A_preflight_is_answered_by_the_proxy()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var response = await SendAsync(
            proxy,
            HttpMethod.Options,
            ProxyHost.AllowedOrigin,
            ("Access-Control-Request-Method", "DELETE"),
            ("Access-Control-Request-Headers", "authorization, content-type"),
            ("Access-Control-Request-Private-Network", "true"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { ProxyHost.AllowedOrigin }));
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Methods"), Is.EqualTo(new[] { "DELETE" }));
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Headers"), Is.EqualTo(new[] { "authorization, content-type" }));
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Private-Network"), Is.EqualTo(new[] { "true" }));
        Assert.That(response.Headers.Contains("Access-Control-Max-Age"), Is.True);
        Assert.That(upstream.Requests, Is.Empty);
    }

    [TestCase("GET")]
    [TestCase("OPTIONS")]
    public async Task Another_origin_gets_nothing_and_nothing_is_sent_for_it(string method)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var response = await SendAsync(proxy, new HttpMethod(method), "https://evil.test", ("Access-Control-Request-Method", "GET"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False);
        Assert.That(await response.Content.ReadAsStringAsync(), Is.Empty);
        Assert.That(upstream.Requests, Is.Empty);
    }

    // Supported and not recommended: the origin of the request is named in the answer, never "*" itself
    [Test]
    public async Task With_a_star_any_origin_may_read_the_answer_and_the_log_warns()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream), ("AllowedOrigins:0", "*"));

        using var response = await SendAsync(proxy, HttpMethod.Get, "https://anywhere.test");
        using var preflight = await SendAsync(proxy, HttpMethod.Options, "https://anywhere.test", ("Access-Control-Request-Method", "GET"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { "https://anywhere.test" }));
        Assert.That(response.Headers.Vary, Does.Contain("Origin"));
        Assert.That(preflight.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { "https://anywhere.test" }));
        Assert.That(proxy.Log.Lines, Has.Some.Contains("Every origin is allowed"));
    }

    // A script of the organization, not a browser
    [Test]
    public async Task A_request_without_an_origin_is_forwarded()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var response = await proxy.Client.GetAsync(new Uri("/main/Patient", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False);
        Assert.That(upstream.Requests, Has.Count.EqualTo(1));
    }

    private static Task<HttpResponseMessage> SendAsync(ProxyHost proxy, HttpMethod method, string origin, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(method, new Uri("/main/Patient/1", UriKind.Relative));
        request.Headers.Add("Origin", origin);
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        return proxy.Client.SendAsync(request);
    }
}
