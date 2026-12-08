using Microsoft.Net.Http.Headers;

namespace FireChart.FhirCorsProxy.Forwarding;

internal static class Cors
{
    private const string Prefix = "Access-Control-";
    private const string RequestPrivateNetwork = "Access-Control-Request-Private-Network";
    private const string AllowPrivateNetwork = "Access-Control-Allow-Private-Network";

    // Browsers keep an answer to a preflight for two hours at most
    private const string MaxAge = "7200";

    public static string Origin(HttpRequest request) => request.Headers.Origin.ToString();

    public static bool IsPreflight(HttpRequest request)
        => HttpMethods.IsOptions(request.Method)
           && request.Headers.ContainsKey(HeaderNames.Origin)
           && request.Headers.ContainsKey(HeaderNames.AccessControlRequestMethod);

    // The headers of the upstream server go: a second Access-Control-Allow-Origin makes a browser refuse the answer
    public static void Apply(HttpContext context)
    {
        var headers = context.Response.Headers;
        foreach (var name in headers.Keys.Where(name => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            headers.Remove(name);
        }

        var origin = Origin(context.Request);
        if (origin.Length == 0)
        {
            return;
        }

        headers.AccessControlAllowOrigin = origin;
        headers.AccessControlExposeHeaders = "*";
        headers.Append(HeaderNames.Vary, HeaderNames.Origin);
    }

    public static void AnswerPreflight(HttpContext context)
    {
        Apply(context);

        var request = context.Request.Headers;
        var headers = context.Response.Headers;
        headers.AccessControlAllowMethods = request.AccessControlRequestMethod;
        headers.AccessControlMaxAge = MaxAge;
        if (request.TryGetValue(HeaderNames.AccessControlRequestHeaders, out var asked))
        {
            // Authorization is not covered by a wildcard, so the headers asked for are named
            headers.AccessControlAllowHeaders = asked;
        }

        if (request.ContainsKey(RequestPrivateNetwork))
        {
            headers[AllowPrivateNetwork] = "true";
        }

        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }
}
