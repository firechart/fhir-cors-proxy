using System.Net;
using FireChart.FhirCorsProxy.Rewriting;
using FireChart.FhirCorsProxy.Settings;
using Yarp.ReverseProxy.Forwarder;

namespace FireChart.FhirCorsProxy.Forwarding;

// Redirect: a page the browser opens itself, the proxy only sends the browser on to it
internal sealed record Upstream(string Name, string Address, HttpMessageInvoker Client, ForwarderRequestConfig Request, bool Redirect);

// The upstream servers of the configuration, each with a connection pool and a certificate check of its own
internal sealed class Upstreams : IDisposable
{
    // No answer is waited for longer when the timeout is switched off
    private static readonly TimeSpan s_noTimeout = TimeSpan.FromDays(20);

    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(15);

    // A connection kept for longer would not see a new address of the upstream server in DNS. A request in flight is not cut
    private static readonly TimeSpan s_connectionLifetime = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, Upstream> _byName;

    public Upstreams(ProxySettings settings, ILoggerFactory logs)
    {
        var log = logs.CreateLogger<Upstreams>();
        _byName = settings.Upstreams.ToDictionary(
            upstream => upstream.Name,
            upstream => new Upstream(upstream.Name, upstream.Address, Client(upstream, log), Request(upstream), upstream.Redirect),
            StringComparer.OrdinalIgnoreCase);

        // An address is known with the default port of its scheme and without it, whichever way the configuration writes it
        var toProxy = new Dictionary<string, string>(StringComparer.Ordinal);
        var toUpstream = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var upstream in settings.Upstreams)
        {
            var atProxy = settings.PublicAddressOf(upstream.Name);
            foreach (var written in DefaultPort.Forms(upstream.Address))
            {
                toProxy.TryAdd(written, atProxy);
            }

            foreach (var written in DefaultPort.Forms(atProxy))
            {
                toUpstream.TryAdd(written, upstream.Address);
            }
        }

        ToUpstream = new AddressMap(toUpstream);

        foreach (var kept in settings.KeepAddresses.SelectMany(DefaultPort.Forms))
        {
            toProxy.TryAdd(kept, kept);
        }

        ToProxy = new AddressMap(toProxy);
    }

    // In a response: the address of an upstream server becomes the address of the proxy
    public AddressMap ToProxy { get; }

    // In a request: back
    public AddressMap ToUpstream { get; }

    public IReadOnlyCollection<Upstream> All => _byName.Values;

    // The server that answers where the first part of an address is no name of another one
    public Upstream? Root => _byName.GetValueOrDefault(ProxySettings.RootUpstream);

    public Upstream? Find(string name) => name == ProxySettings.RootUpstream ? null : _byName.GetValueOrDefault(name);

    public void Dispose()
    {
        foreach (var upstream in _byName.Values)
        {
            upstream.Client.Dispose();
        }
    }

    private static ForwarderRequestConfig Request(UpstreamSettings upstream)
        => new() { ActivityTimeout = upstream.Timeout == Timeout.InfiniteTimeSpan ? s_noTimeout : upstream.Timeout };

    private static HttpMessageInvoker Client(UpstreamSettings upstream, ILogger log)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = s_connectTimeout,
            PooledConnectionLifetime = s_connectionLifetime,
            EnableMultipleHttp2Connections = true
        };
        handler.SslOptions.RemoteCertificateValidationCallback = UpstreamCertificate.Check(upstream, log);
        return new HttpMessageInvoker(handler, disposeHandler: true);
    }
}
