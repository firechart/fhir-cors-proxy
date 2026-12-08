using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;

namespace FireChart.FhirCorsProxy.Forwarding;

// At the start: can every upstream server be reached, and is its certificate accepted. Said in the log, the proxy starts anyway
internal sealed partial class UpstreamCheck(Upstreams upstreams, ILogger<UpstreamCheck> log) : BackgroundService
{
    // What the request of the check names itself, so the log of an upstream server tells it from a request of a client
    public static readonly string UserAgent = $"fhir-cors-proxy/{Version()} (startup check)";

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(upstreams.All.Select(upstream => CheckAsync(upstream, stoppingToken)));

    private async Task CheckAsync(Upstream upstream, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(s_timeout);

        try
        {
            // Any answer shows the way is open: a server may well refuse a HEAD of its base address
            using var request = new HttpRequestMessage(HttpMethod.Head, upstream.Address);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = await upstream.Client.SendAsync(request, timeout.Token);

            if (response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            {
                Unavailable(log, upstream.Name, (int)response.StatusCode);
            }
            else
            {
                Reachable(log, upstream.Name);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            Silent(log, upstream.Name, (int)s_timeout.TotalSeconds);
        }
#pragma warning disable CA1031 // A check never stops the proxy, and the text of an exception stays out of the log
        catch (Exception e)
#pragma warning restore CA1031
        {
            if (Chain(e).Any(inner => inner is AuthenticationException))
            {
                // The reason is in the line of the certificate check before this one
                Untrusted(log, upstream.Name);
            }
            else
            {
                Unreachable(log, upstream.Name, string.Join(" < ", Chain(e).Select(Kind)));
            }
        }
    }

    internal static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            yield return e;
        }
    }

    internal static string Kind(Exception exception)
        => exception is SocketException socket ? $"{nameof(SocketException)}:{socket.SocketErrorCode}" : exception.GetType().Name;

    private static string Version()
    {
        var version = typeof(UpstreamCheck).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var build = version.IndexOf('+', StringComparison.Ordinal);
        return build < 0 ? version : version[..build];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Upstream '{Upstream}' is reachable")]
    private static partial void Reachable(ILogger log, string upstream);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream '{Upstream}' is reachable and answers {Status}: what stands in front of the server says the server is down")]
    private static partial void Unavailable(ILogger log, string upstream, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream '{Upstream}' did not answer in {Seconds} s at the start. The proxy will keep trying with every request")]
    private static partial void Silent(ILogger log, string upstream, int seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream '{Upstream}' cannot be used: its TLS certificate is refused. See CertificateAuthority and CertificateSha256")]
    private static partial void Untrusted(ILogger log, string upstream);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream '{Upstream}' cannot be reached at the start: {Kind}. The proxy will keep trying with every request")]
    private static partial void Unreachable(ILogger log, string upstream, string kind);
}
