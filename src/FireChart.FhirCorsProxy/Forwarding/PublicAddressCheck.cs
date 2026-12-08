using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using FireChart.FhirCorsProxy.Settings;

namespace FireChart.FhirCorsProxy.Forwarding;

// What tells this running proxy from any other: made at the start, answered by the health address
internal sealed record ProxyInstance(string Id)
{
    public const string Header = "X-Cors-Proxy-Instance";

    public static ProxyInstance New() => new(Guid.NewGuid().ToString("N"));
}

// Once the proxy listens: does PublicAddress lead back to this proxy. It asks its own health address there and looks for its own
// instance in the answer. Said in the log, the proxy runs whatever the check finds.
// The certificate there is looked at and never refused: nothing secret is sent, the proxy knows itself by its instance, and a
// certificate of an authority the image does not know (self-signed, of the organization) is the business of the browsers
internal sealed partial class PublicAddressCheck(ProxySettings settings, ProxyInstance instance, IHostApplicationLifetime lifetime, ILogger<PublicAddressCheck> log)
    : BackgroundService
{
    private const int Attempts = 3;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    // What stands in front of the proxy (a tunnel, a balancer) may come up a moment later
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(3);

    private enum Certificate
    {
        Trusted,
        UnknownAuthority,
        NotValidNow,
        AnotherName
    }

    private Certificate _certificate = Certificate.Trusted;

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
#pragma warning disable CA5359 // The request to itself carries nothing, and the answer is known by the instance: the certificate is reported, not judged
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, chain, errors) =>
            {
                _certificate = Look(chain, errors);
                return true;
            };
#pragma warning restore CA5359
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
                Reached();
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
            return string.Join(" < ", UpstreamCheck.Chain(e).Select(UpstreamCheck.Kind));
        }
    }

    private void Reached()
    {
        switch (_certificate)
        {
            case Certificate.AnotherName:
                ReachedAnotherName(log, settings.PublicAddress);
                break;
            case Certificate.NotValidNow:
                ReachedNotValidNow(log, settings.PublicAddress);
                break;
            case Certificate.UnknownAuthority:
                ReachedUnknownAuthority(log, settings.PublicAddress);
                break;
            default:
                Reached(log, settings.PublicAddress);
                break;
        }
    }

    // What a browser would not forgive first
    private static Certificate Look(X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return Certificate.Trusted;
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return Certificate.AnotherName;
        }

        return chain is not null && chain.ChainStatus.Any(status => status.Status.HasFlag(X509ChainStatusFlags.NotTimeValid))
            ? Certificate.NotValidNow
            : Certificate.UnknownAuthority;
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Public address {PublicAddress} reaches this proxy. Its TLS certificate is of an authority the proxy does not know (self-signed, or of your own authority): the browsers of the users must trust it")]
    private static partial void ReachedUnknownAuthority(ILogger log, string publicAddress);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public address {PublicAddress} reaches this proxy, but its TLS certificate is expired or not valid yet: the browsers refuse it. Replace the certificate")]
    private static partial void ReachedNotValidNow(ILogger log, string publicAddress);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public address {PublicAddress} reaches this proxy, but its TLS certificate is of another host name: the browsers refuse it. Check PublicAddress and the names of the certificate")]
    private static partial void ReachedAnotherName(ILogger log, string publicAddress);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public address {PublicAddress} is answered ({Status}), but not by this proxy: it leads to another service, or to another instance behind a load balancer. Check PublicAddress and the route to this proxy")]
    private static partial void Another(ILogger log, string publicAddress, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public address {PublicAddress} cannot be reached from the proxy itself: {Reason}. Expected where the host cannot reach its own public address (NAT, split DNS, no way out): then set CheckPublicAddress to false. Else check PublicAddress and its DNS name")]
    private static partial void Unreachable(ILogger log, string publicAddress, string reason);
}
