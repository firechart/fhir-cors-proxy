using Microsoft.Net.Http.Headers;

namespace FireChart.FhirCorsProxy.Forwarding;

// An error of the proxy itself, told apart from an error of the upstream server by the header
internal sealed record ProxyError(int Status, string Code, string IssueCode, string Text)
{
    public const string Header = "X-Cors-Proxy-Error";

    public static ProxyError UnknownUpstream { get; }
        = new(StatusCodes.Status404NotFound, "unknown-upstream", "not-found", "FHIR CORS Proxy: no upstream server with this name is configured.");

    public static ProxyError Failed { get; }
        = new(StatusCodes.Status500InternalServerError, "proxy-failed", "exception", "FHIR CORS Proxy: the proxy failed, see its log.");

    public static ProxyError OriginNotAllowed { get; }
        = new(StatusCodes.Status403Forbidden, "origin-not-allowed", "forbidden", "FHIR CORS Proxy: this origin is not allowed.");

    public static ProxyError RedirectOnly { get; }
        = new(StatusCodes.Status405MethodNotAllowed, "redirect-only", "not-supported", "FHIR CORS Proxy: this address only sends a browser on to a page, by GET.");

    public static ProxyError Unreachable(string upstream)
        => new(StatusCodes.Status502BadGateway, "upstream-unreachable", "transient", $"FHIR CORS Proxy: the upstream server '{upstream}' cannot be reached.");

    public static ProxyError Tls(string upstream)
        => new(StatusCodes.Status502BadGateway, "upstream-tls", "security", $"FHIR CORS Proxy: the TLS certificate of the upstream server '{upstream}' is refused.");

    public static ProxyError TimedOut(string upstream)
        => new(StatusCodes.Status504GatewayTimeout, "upstream-timeout", "timeout", $"FHIR CORS Proxy: the upstream server '{upstream}' did not answer in time.");

    // An OperationOutcome from a fixed form: the texts are ours and hold nothing to escape
    public async Task WriteAsync(HttpContext context)
    {
        var response = context.Response;
        response.Clear();
        Cors.Apply(context);
        response.StatusCode = Status;
        response.Headers[Header] = Code;
        response.Headers.CacheControl = "no-store";

        var accept = context.Request.Headers.Accept.ToString();
        var isXml = accept.Contains("xml", StringComparison.OrdinalIgnoreCase) && !accept.Contains("json", StringComparison.OrdinalIgnoreCase);
        if (isXml)
        {
            response.ContentType = "application/fhir+xml; charset=utf-8";
            await response.WriteAsync(
                $"""<OperationOutcome xmlns="http://hl7.org/fhir"><issue><severity value="error"/><code value="{IssueCode}"/><diagnostics value="{Text}"/></issue></OperationOutcome>""",
                context.RequestAborted);
        }
        else
        {
            response.ContentType = "application/fhir+json; charset=utf-8";
            await response.WriteAsync(
                $$"""{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"{{IssueCode}}","diagnostics":"{{Text}}"}]}""",
                context.RequestAborted);
        }
    }

    public static void Mark(HttpResponse response, ProxyError error)
    {
        response.StatusCode = error.Status;
        response.Headers[Header] = error.Code;
        response.Headers[HeaderNames.CacheControl] = "no-store";
    }
}
