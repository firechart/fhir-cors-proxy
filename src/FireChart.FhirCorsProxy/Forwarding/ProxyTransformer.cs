using FireChart.FhirCorsProxy.Rewriting;
using Microsoft.Net.Http.Headers;
using Yarp.ReverseProxy.Forwarder;

namespace FireChart.FhirCorsProxy.Forwarding;

// What the proxy changes in a request on its way to an upstream server and in the answer on its way back
internal sealed class ProxyTransformer(Upstreams upstreams) : HttpTransformer
{
    private static readonly string[] s_notForwarded =
    [
        HeaderNames.Origin,
        HeaderNames.Cookie,
        HeaderNames.AccessControlRequestMethod,
        HeaderNames.AccessControlRequestHeaders,
        HeaderNames.AcceptEncoding
    ];

    private const string Name = "fhir-cors-proxy";

    private static readonly string[] s_addresses =[HeaderNames.Location, HeaderNames.ContentLocation, HeaderNames.Link];

    public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

        // The name of the upstream server, not of the proxy
        proxyRequest.Headers.Host = null;
        foreach (var name in s_notForwarded)
        {
            proxyRequest.Headers.Remove(name);
        }

        // A compressed text cannot be searched for addresses
        proxyRequest.Headers.TryAddWithoutValidation(HeaderNames.AcceptEncoding, "identity");

        // Added to what the client sent: the upstream server sees that the request came through a proxy
        proxyRequest.Headers.TryAddWithoutValidation(HeaderNames.Via, Via(httpContext.Request.Protocol));
    }

    private static string Via(string protocol)
    {
        const string Http = "HTTP/";
        var version = protocol.StartsWith(Http, StringComparison.OrdinalIgnoreCase) ? protocol[Http.Length..] : protocol;
        return $"{version} {Name}";
    }

    public override async ValueTask<bool> TransformResponseAsync(HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
    {
        var hasBody = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
        if (proxyResponse is null)
        {
            return hasBody;
        }

        var headers = httpContext.Response.Headers;
        headers.Remove(HeaderNames.SetCookie);
        headers.Append(HeaderNames.Via, Via(proxyResponse.Version.ToString()));
        Cors.Apply(httpContext);

        foreach (var name in s_addresses)
        {
            if (headers.TryGetValue(name, out var values))
            {
                headers[name] = values.Select(value => value is null ? value : upstreams.ToProxy.Rewrite(value)).ToArray();
            }
        }

        var content = proxyResponse.Content.Headers;
        if (hasBody && TextContent.IsText(content.ContentType?.MediaType, string.Join(',', content.ContentEncoding)))
        {
            // The forwarder copies the content of the answer after this method: it gets the rewritten one, of an unknown length
            var body = await proxyResponse.Content.ReadAsStreamAsync(cancellationToken);
            proxyResponse.Content = new StreamContent(new RewritingStream(body, upstreams.ToProxy));
            headers.ContentLength = null;
        }

        return hasBody;
    }
}
