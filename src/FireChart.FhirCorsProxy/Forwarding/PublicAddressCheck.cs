using System.Security.Authentication;
using FireChart.FhirCorsProxy.Settings;

namespace FireChart.FhirCorsProxy.Forwarding;

// What tells this running proxy from any other: made at the start, answered by the health address
internal sealed record ProxyInstance(string Id)
{
    public const string Header = "X-Cors-Proxy-Instance";

    public static ProxyInstance New() => new(Guid.NewGuid().ToString("N"));
}

// Once the proxy listens: does PublicAddress lead back to this proxy. It asks its own health address there and looks for its own
// instance in the answer. Said in the log, the proxy runs whatever the check finds
internal sealed partial class PublicAddressCheck(ProxySettings settings, ProxyInstance instance, IHostApplicationLifetime lifetime, ILogger<PublicAddressCheck> log)
    : BackgroundService
{
    private const int Attempts = 3;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    // What stands in front of the proxy (a tunnel, a balancer) may come up a moment later
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.CheckPublicAddress || settings.PublicAddress.Length == 0)
        {
            return;
        }

        try
        {
            await StartedAsync(stoppingToken);

            // A redirect is an answer of something else: the address the browsers use is the one after it
            using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

            string? failure = null;
            for (var attempt = 1; attempt <= Attempts; attempt++)
            {
                failure = await AskAsync(client, stoppingToken);
                if (failure is null)
                {
                    return;
                }

                if (attempt < Attempts)
                {
                    await Task.Delay(s_pause, stoppingToken);
                }
            }

            Unreachable(log, settings.PublicAddress, failure!);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    // null: somebody answered, and the log says who. Else why nobody did
    private async Task<string?> AskAsync(HttpClient client, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(s_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.PublicAddress}/{ProxySettings.HealthPath}");
            request.Headers.TryAddWithoutValidation("User-Agent", UpstreamCheck.UserAgent);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if (response.Headers.TryGetValues(ProxyInstance.Header, out var ids) && ids.Contains(instance.Id, StringComparer.Ordinal))
            {
                Reached(log, settings.PublicAddress);
            }
            else
            {
                Another(log, settings.PublicAddress, (int)response.StatusCode);
            }

            return null;
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return $"no answer in {(int)s_timeout.TotalSeconds} s";
        }
#pragma warning disable CA1031 // A check never stops the proxy, and the text of an exception stays out of the log
        catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return UpstreamCheck.Chain(e).Any(inner => inner is AuthenticationException)
                ? "its TLS certificate is refused"
                : string.Join(" < ", UpstreamCheck.Chain(e).Select(UpstreamCheck.Kind));
        }
    }

    private async Task StartedAsync(CancellationToken stopping)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStart = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStop = stopping.Register(() => started.TrySetCanceled(stopping));
        await started.Task;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Public address {PublicAddress} reaches this proxy")]
    private static partial void Reached(ILogger log, string publicAddress);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public address {PublicAddress} is answered ({Status}), but not by this proxy: it leads to another service, or to another instance behind a load balancer. Check PublicAddress and the route to this proxy")]
    private static partial void Another(ILogger log, string publicAddress, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public address {PublicAddress} cannot be reached from the proxy itself: {Reason}. Expected where the host cannot reach its own public address (NAT, split DNS, no way out): then set CheckPublicAddress to false. Else check PublicAddress, its DNS name and its certificate")]
    private static partial void Unreachable(ILogger log, string publicAddress, string reason);
}
