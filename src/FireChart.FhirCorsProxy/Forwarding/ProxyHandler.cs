using System.Net.Sockets;
using System.Security.Authentication;
using FireChart.FhirCorsProxy.Rewriting;
using FireChart.FhirCorsProxy.Settings;
using Yarp.ReverseProxy.Forwarder;

namespace FireChart.FhirCorsProxy.Forwarding;

// Every request but the health address: the check of the origin, the choice of the upstream server, the forwarding, the errors
internal sealed partial class ProxyHandler(ProxySettings settings, Upstreams upstreams, IHttpForwarder forwarder, ILogger<ProxyHandler> log)
{
    // A body up to this size is rewritten in memory and keeps a Content-Length, which some servers require
    private const int SmallBody = 1024 * 1024;

    private readonly ProxyTransformer _transformer = new(upstreams);

    public async Task HandleAsync(HttpContext context)
    {
        try
        {
            await ForwardAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // The text of an exception may hold the address of the request, so it never reaches the log of the web server
        catch (Exception e)
#pragma warning restore CA1031
        {
            Failed(log, Kind(e));
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                await ProxyError.Failed.WriteAsync(context);
            }
        }
    }

    private async Task ForwardAsync(HttpContext context)
    {
        var request = context.Request;
        var origin = Cors.Origin(request);
        if (origin.Length > 0 && !settings.Allows(origin))
        {
            // No headers of CORS: the browser refuses the answer, and nothing is sent to an upstream server
            ProxyError.Mark(context.Response, ProxyError.OriginNotAllowed);
            return;
        }

        if (Cors.IsPreflight(request))
        {
            Cors.AnswerPreflight(context);
            return;
        }

        var name = request.Path.Value?.Split('/', 3, StringSplitOptions.None).ElementAtOrDefault(1) ?? "";
        var upstream = upstreams.Find(name);
        if (upstream is not null)
        {
            request.Path.StartsWithSegments("/" + name, StringComparison.OrdinalIgnoreCase, out var matched, out var rest);
            request.PathBase = request.PathBase.Add(matched);
            request.Path = rest;
        }
        else if (upstreams.Root is { } root)
        {
            // No name in the address: the whole path is of the server at the root
            upstream = root;
        }
        else
        {
            await ProxyError.UnknownUpstream.WriteAsync(context);
            return;
        }

        if (request.QueryString.HasValue)
        {
            request.QueryString = new QueryString(upstreams.ToUpstream.Rewrite(request.QueryString.Value!));
        }

        if (upstream.Redirect)
        {
            await RedirectAsync(context, upstream);
            return;
        }

        await RewriteBodyAsync(request, context.RequestAborted);

        var error = await forwarder.SendAsync(context, upstream.Address, upstream.Client, upstream.Request, _transformer, context.RequestAborted);
        if (error != ForwarderError.None)
        {
            await OnErrorAsync(context, upstream, error);
        }
    }

    // The authorization page of SMART: the browser is sent to the real one, the address of the proxy in the query (aud) put back
    private static async Task RedirectAsync(HttpContext context, Upstream upstream)
    {
        var request = context.Request;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            await ProxyError.RedirectOnly.WriteAsync(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status302Found;
        context.Response.Headers.Location = upstream.Address + request.Path.ToUriComponent() + request.QueryString.ToUriComponent();
        context.Response.Headers.CacheControl = "no-store";
    }

    private async Task RewriteBodyAsync(HttpRequest request, CancellationToken cancellation)
    {
        var hasBody = request.ContentLength > 0 || request.Headers.ContainsKey("Transfer-Encoding");
        if (!hasBody || !TextContent.IsText(request.ContentType, request.Headers.ContentEncoding))
        {
            return;
        }

        if (request.ContentLength is not { } length || length > SmallBody)
        {
            request.Body = new RewritingStream(request.Body, upstreams.ToUpstream);
            request.ContentLength = null;
            return;
        }

        var body = new byte[length];
        await request.Body.ReadExactlyAsync(body, cancellation);
        var rewritten = upstreams.ToUpstream.Rewrite(body);
        request.Body = new MemoryStream(rewritten, writable: false);
        request.ContentLength = rewritten.Length;
    }

    private async Task OnErrorAsync(HttpContext context, Upstream upstream, ForwarderError error)
    {
        // The client went away: nothing to tell and nobody to tell it to
        if (error is ForwarderError.RequestCanceled or ForwarderError.RequestBodyCanceled or ForwarderError.RequestBodyClient
            or ForwarderError.ResponseBodyCanceled or ForwarderError.ResponseBodyClient)
        {
            return;
        }

        var exception = context.Features.Get<IForwarderErrorFeature>()?.Exception;
        UpstreamFailed(log, upstream.Name, error, exception is null ? "" : Kind(exception));

        if (context.Response.HasStarted)
        {
            // The status went out already: the connection is cut, the client sees an answer that broke off
            context.Abort();
            return;
        }

        var answer = error == ForwarderError.RequestTimedOut ? ProxyError.TimedOut(upstream.Name)
            : IsTls(exception) ? ProxyError.Tls(upstream.Name)
            : ProxyError.Unreachable(upstream.Name);
        await answer.WriteAsync(context);
    }

    private static bool IsTls(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is AuthenticationException)
            {
                return true;
            }
        }

        return false;
    }

    // The kinds of an exception and of what caused it, never its text
    private static string Kind(Exception exception)
    {
        var kinds = new List<string>();
        for (var e = exception; e is not null; e = e.InnerException)
        {
            kinds.Add(e is SocketException socket ? $"{nameof(SocketException)}:{socket.SocketErrorCode}" : e.GetType().Name);
        }

        return string.Join(" < ", kinds);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream '{Upstream}' failed: {Error} ({Kind})")]
    private static partial void UpstreamFailed(ILogger log, string upstream, ForwarderError error, string kind);

    [LoggerMessage(Level = LogLevel.Error, Message = "The proxy failed on a request: {Kind}")]
    private static partial void Failed(ILogger log, string kind);
}
