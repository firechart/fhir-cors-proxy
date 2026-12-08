using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FireChart.FhirCorsProxy.Tests;

// The proxy on a real port: the forwarder needs a real server on both of its sides
internal sealed class ProxyHost : IAsyncDisposable
{
    public const string PublicAddress = "https://proxy.test";
    public const string AllowedOrigin = "https://app.test";

    private readonly WebApplicationFactory<Program> _factory;

    public ProxyHost(params (string Key, string Value)[] settings)
        : this(0, settings)
    {
    }

    // port: a port of the computer known before the start, for a test whose PublicAddress is the proxy itself
    public ProxyHost(int port, params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            ["PublicAddress"] = PublicAddress,
            ["CheckPublicAddress"] = "false",
            ["AllowedOrigins:0"] = AllowedOrigin,
            ["Serilog:WriteTo:File:Enabled"] = "false",
            ["Serilog:WriteTo:Console:Enabled"] = "false"
        };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(values));
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(Log));
        });
        if (port == 0)
        {
            _factory.UseKestrel(0);
        }
        else
        {
            _factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, port));
        }
        _factory.StartServer();

        // A client of our own: no redirects followed, no cookies kept, nothing decompressed behind the test
        var address = _factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        {
            BaseAddress = new Uri(address),
            Timeout = TimeSpan.FromSeconds(60)
        };
    }

    public CapturedLog Log { get; } = new();

    public HttpClient Client { get; }

    public static (string Key, string Value) Upstream(string name, FakeUpstream upstream) => ($"Upstreams:{name}:Address", upstream.Address);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
        Log.Dispose();
    }
}
