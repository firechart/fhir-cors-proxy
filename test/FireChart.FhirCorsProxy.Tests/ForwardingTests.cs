using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class ForwardingTests
{
    private const string Main = ProxyHost.PublicAddress + "/main";

    [Test]
    public async Task The_addresses_of_an_answer_lead_back_to_the_proxy()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) =>
        {
            context.Response.Headers.ContentLocation = upstream.Address + "/Patient/1/_history/2";
            context.Response.Headers.Location = upstream.Address + "/Patient/1";
            return FakeUpstream.JsonAsync(
                context,
                $$"""{"link":[{"relation":"next","url":"{{upstream.Address}}?_getpages=7"}],"entry":[{"fullUrl":"{{upstream.Address}}/Patient/1"}],"system":"http://loinc.org"}""");
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var response = await proxy.Client.GetAsync(new Uri("/main/Patient?name=a", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(body, Is.EqualTo($$"""{"link":[{"relation":"next","url":"{{Main}}?_getpages=7"}],"entry":[{"fullUrl":"{{Main}}/Patient/1"}],"system":"http://loinc.org"}"""));
        Assert.That(response.Content.Headers.ContentLocation?.OriginalString, Is.EqualTo(Main + "/Patient/1/_history/2"));
        Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo(Main + "/Patient/1"));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/fhir+json"));
        Assert.That(upstream.Requests.Single().PathAndQuery, Is.EqualTo("/fhir/Patient?name=a"));
    }

    // "Upstreams": { "/": ... }: one server at the root of the proxy, the others still by their names
    [Test]
    public async Task The_server_at_the_root_answers_without_a_name_in_the_address()
    {
        await using var fhir = await FakeUpstream.StartAsync();
        fhir.Answer = (context, _) => FakeUpstream.JsonAsync(
            context,
            $$"""{"link":[{"relation":"next","url":"{{fhir.Address}}?_getpages=7"}],"entry":[{"fullUrl":"{{fhir.Address}}/Patient/1"}]}""");
        await using var token = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("/", fhir), ProxyHost.Upstream("token", token));

        using var list = await proxy.Client.GetAsync(new Uri($"/Patient?subject={ProxyHost.PublicAddress}/Patient/1", UriKind.Relative));
        var body = await list.Content.ReadAsStringAsync();
        using var root = await proxy.Client.GetAsync(new Uri("/", UriKind.Relative));
        using var named = await proxy.Client.PostAsync(new Uri("/token", UriKind.Relative), null);
        using var health = await proxy.Client.GetAsync(new Uri("/healthz", UriKind.Relative));

        Assert.That(body, Is.EqualTo(
            $$"""{"link":[{"relation":"next","url":"{{ProxyHost.PublicAddress}}?_getpages=7"}],"entry":[{"fullUrl":"{{ProxyHost.PublicAddress}}/Patient/1"}]}"""));
        Assert.That(fhir.Requests.Select(request => request.PathAndQuery), Is.EqualTo(new[] { $"/fhir/Patient?subject={fhir.Address}/Patient/1", "/fhir/" }));
        Assert.That(token.Requests.Single().PathAndQuery, Is.EqualTo("/fhir"));
        Assert.That(await health.Content.ReadAsStringAsync(), Is.EqualTo("ok"));
    }

    [Test]
    public async Task A_request_reaches_the_upstream_server_with_its_own_addresses()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        var encoded = Uri.EscapeDataString(Main + "/Patient/1");
        using var search = await proxy.Client.GetAsync(new Uri($"/main/Observation?subject={Main}/Patient/1&patient={encoded}", UriKind.Relative));

        using var content = new StringContent($$$"""{"subject":{"reference":"{{{Main}}}/Patient/1"}}""", Encoding.UTF8, "application/fhir+json");
        using var update = await proxy.Client.PutAsync(new Uri("/main/Observation/5", UriKind.Relative), content);

        var requests = upstream.Requests.ToArray();
        Assert.That(requests[0].PathAndQuery, Is.EqualTo($"/fhir/Observation?subject={upstream.Address}/Patient/1&patient={Uri.EscapeDataString(upstream.Address + "/Patient/1")}"));
        Assert.That(requests[1].Method, Is.EqualTo("PUT"));
        Assert.That(requests[1].Body, Is.EqualTo($$$"""{"subject":{"reference":"{{{upstream.Address}}}/Patient/1"}}"""));
        Assert.That(requests[1].Headers["Content-Length"], Is.EqualTo(requests[1].Body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(requests[1].Headers["Host"], Is.EqualTo(new Uri(upstream.Origin).Authority));
    }

    [TestCase("DELETE")]
    [TestCase("PATCH")]
    [TestCase("POST")]
    [TestCase("HEAD")]
    [TestCase("OPTIONS")]
    public async Task Every_method_is_forwarded(string method)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri("/main/Patient/1", UriKind.Relative));
        using var response = await proxy.Client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(upstream.Requests.Single().Method, Is.EqualTo(method));
    }

    [Test]
    public async Task The_address_alone_is_the_base_of_the_upstream_server()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var proxy = new ProxyHost(ProxyHost.Upstream("Main", upstream));

        using var bare = await proxy.Client.GetAsync(new Uri("/main", UriKind.Relative));
        using var metadata = await proxy.Client.GetAsync(new Uri("/MAIN/metadata", UriKind.Relative));

        Assert.That(upstream.Requests.Select(request => request.PathAndQuery), Is.EqualTo(new[] { "/fhir", "/fhir/metadata" }));
    }

    [Test]
    public async Task What_is_no_text_passes_as_it_is()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        var bytes = Encoding.UTF8.GetBytes("%PDF " + upstream.Address + "/Patient/1");
        upstream.Answer = async (context, _) =>
        {
            context.Response.ContentType = "application/pdf";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes);
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var response = await proxy.Client.GetAsync(new Uri("/main/Binary/1", UriKind.Relative));

        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(bytes));
        Assert.That(response.Content.Headers.ContentLength, Is.EqualTo(bytes.Length));
    }

    // Over the default limit of the web server for a request, and over what the proxy would hold in memory
    [Test]
    public async Task A_large_text_goes_both_ways_in_a_stream()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, received) => FakeUpstream.JsonAsync(context, received.Body);
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        var line = $$"""{"fullUrl":"{{Main}}/Patient/1","note":"{{new string('x', 211)}}"},""" + "\n";
        var text = new StringBuilder(36 * 1024 * 1024);
        while (text.Length < 35 * 1024 * 1024)
        {
            text.Append(line);
        }

        using var content = new StringContent(text.ToString(), Encoding.UTF8, "application/fhir+json");
        using var response = await proxy.Client.PostAsync(new Uri("/main", UriKind.Relative), content);
        var answer = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(upstream.Requests.Single().Body, Does.StartWith($$"""{"fullUrl":"{{upstream.Address}}/Patient/1","""));
        Assert.That(upstream.Requests.Single().Body, Does.Not.Contain(ProxyHost.PublicAddress));
        Assert.That(answer.Length, Is.EqualTo(text.Length));
        Assert.That(answer == text.ToString(), "the answer is the text sent, the addresses back in the form of the proxy");
    }

    [Test]
    public async Task Cookies_do_not_pass()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) =>
        {
            context.Response.Headers.SetCookie = "session=1";
            return FakeUpstream.JsonAsync(context, "{}");
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/main/Patient", UriKind.Relative));
        request.Headers.Add("Cookie", "session=1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-1");
        using var response = await proxy.Client.SendAsync(request);

        var received = upstream.Requests.Single();
        Assert.That(received.Headers.ContainsKey("Cookie"), Is.False);
        Assert.That(received.Headers["Authorization"], Is.EqualTo("Bearer token-1"));
        Assert.That(response.Headers.Contains("Set-Cookie"), Is.False);
    }

    [Test]
    public async Task The_proxy_names_itself_and_leaves_the_user_agent_of_the_client()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) =>
        {
            context.Response.Headers.Via = "1.1 gateway";
            return FakeUpstream.JsonAsync(context, "{}");
        };
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/main/Patient", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("User-Agent", "Client/1.0");
        request.Headers.TryAddWithoutValidation("Via", "1.1 egress");
        using var response = await proxy.Client.SendAsync(request);

        var received = upstream.Requests.Single();
        Assert.That(received.Headers["User-Agent"], Is.EqualTo("Client/1.0"));
        Assert.That(received.Headers["Via"], Is.EqualTo("1.1 egress,1.1 fhir-cors-proxy").Or.EqualTo("1.1 egress, 1.1 fhir-cors-proxy"));
        Assert.That(string.Join(", ", response.Headers.GetValues("Via")), Is.EqualTo("1.1 gateway, 1.1 fhir-cors-proxy"));
    }

    [Test]
    public async Task The_answer_is_compressed_for_the_client_and_asked_plain_of_the_upstream_server()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) => FakeUpstream.JsonAsync(context, $$"""{"url":"{{upstream.Address}}/Patient","pad":"{{new string('a', 4000)}}"}""");
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/main/Patient", UriKind.Relative));
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using var response = await proxy.Client.SendAsync(request);

        await using var plain = new System.IO.Compression.GZipStream(await response.Content.ReadAsStreamAsync(), System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(plain);
        var body = await reader.ReadToEndAsync();

        Assert.That(response.Content.Headers.ContentEncoding, Is.EqualTo(new[] { "gzip" }));
        Assert.That(body, Does.StartWith($$"""{"url":"{{Main}}/Patient","""));
        Assert.That(upstream.Requests.Single().Headers["Accept-Encoding"], Is.EqualTo("identity"));
    }

    // SMART: the token endpoint is an upstream of its own, the authorization endpoint beside it is a page for the browser
    [Test]
    public async Task An_address_to_keep_stays_and_another_upstream_is_replaced()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) => FakeUpstream.JsonAsync(
            context,
            $$"""{"authorization_endpoint":"{{upstream.Address}}/oauth/authorize","token_endpoint":"{{upstream.Origin}}/sso/token","issuer":"{{upstream.Address}}"}""");
        await using var proxy = new ProxyHost(
            ProxyHost.Upstream("main", upstream),
            ("Upstreams:auth:Address", upstream.Origin + "/sso/token"),
            ("KeepAddresses:0", upstream.Address + "/oauth/authorize"));

        var configuration = await proxy.Client.GetStringAsync(new Uri("/main/.well-known/smart-configuration", UriKind.Relative));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["redirect_uri"] = "https://app.test/" });
        using var token = await proxy.Client.PostAsync(new Uri("/auth", UriKind.Relative), form);

        Assert.That(configuration, Is.EqualTo(
            $$"""{"authorization_endpoint":"{{upstream.Address}}/oauth/authorize","token_endpoint":"{{ProxyHost.PublicAddress}}/auth","issuer":"{{Main}}"}"""));
        Assert.That(upstream.Requests.Last().PathAndQuery, Is.EqualTo("/sso/token"));
        Assert.That(upstream.Requests.Last().Body, Is.EqualTo("grant_type=authorization_code&redirect_uri=https%3A%2F%2Fapp.test%2F"));
    }

    // SMART: an authorization server that checks the audience refuses the address of the proxy, and the browser opens that page itself
    [Test]
    public async Task The_authorization_page_is_a_redirect_with_the_audience_of_the_upstream_server()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Answer = (context, _) => FakeUpstream.JsonAsync(context, $$"""{"authorization_endpoint":"{{upstream.Origin}}/sso/authorize"}""");
        await using var proxy = new ProxyHost(
            ProxyHost.Upstream("main", upstream),
            ("Upstreams:authorize:Address", upstream.Origin + "/sso/authorize"),
            ("Upstreams:authorize:Redirect", "true"));

        var configuration = await proxy.Client.GetStringAsync(new Uri("/main/.well-known/smart-configuration", UriKind.Relative));
        var query = $"?response_type=code&redirect_uri={Uri.EscapeDataString("https://app.test/back")}&state=Zq7&aud=";
        using var page = await proxy.Client.GetAsync(new Uri("/authorize" + query + Uri.EscapeDataString(Main), UriKind.Relative));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["aud"] = Main });
        using var posted = await proxy.Client.PostAsync(new Uri("/authorize", UriKind.Relative), form);

        Assert.That(configuration, Is.EqualTo($$"""{"authorization_endpoint":"{{ProxyHost.PublicAddress}}/authorize"}"""));
        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.Found));
        Assert.That(page.Headers.Location?.OriginalString, Is.EqualTo(upstream.Origin + "/sso/authorize" + query + Uri.EscapeDataString(upstream.Address)));
        Assert.That(posted.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        Assert.That(posted.Headers.GetValues("X-Cors-Proxy-Error"), Is.EqualTo(new[] { "redirect-only" }));
        Assert.That(upstream.Requests, Has.Count.EqualTo(1), "only the configuration was asked of the server");
        Assert.That(proxy.Log.Lines, Has.None.Contains("Zq7"));
    }

    [Test]
    public async Task An_error_of_the_upstream_server_passes_as_it_is()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        const string Outcome = """{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"invalid"}]}""";
        upstream.Answer = (context, _) => FakeUpstream.JsonAsync(context, Outcome, StatusCodes.Status422UnprocessableEntity);
        await using var proxy = new ProxyHost(ProxyHost.Upstream("main", upstream));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/main/Patient?bad=1", UriKind.Relative));
        request.Headers.Add("Origin", ProxyHost.AllowedOrigin);
        using var response = await proxy.Client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(Outcome));
        Assert.That(response.Headers.Contains("X-Cors-Proxy-Error"), Is.False);
        Assert.That(response.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { ProxyHost.AllowedOrigin }));
    }
}
