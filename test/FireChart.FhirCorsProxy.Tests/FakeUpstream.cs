using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FireChart.FhirCorsProxy.Tests;

internal sealed record Received(string Method, string PathAndQuery, IReadOnlyDictionary<string, string> Headers, string Body);

// A server that stands for a FHIR server: it records what reaches it and answers as the test says
internal sealed class FakeUpstream : IAsyncDisposable
{
    public const string BasePath = "/fhir";

    private readonly WebApplication _app;

    private FakeUpstream(WebApplication app, string scheme)
    {
        _app = app;
        var port = new Uri(app.Urls.Single()).Port;
        Origin = $"{scheme}://127.0.0.1:{port}";
        Address = Origin + BasePath;
    }

    public string Origin { get; }

    public string Address { get; }

    public ConcurrentQueue<Received> Requests { get; } = new();

    // The requests of the check the proxy makes at its start, kept apart from those it forwards
    public ConcurrentQueue<Received> Checks { get; } = new();

    public int CheckStatus { get; set; } = StatusCodes.Status405MethodNotAllowed;

    public Func<HttpContext, Received, Task> Answer { get; set; } = (context, _) => JsonAsync(context, "{}");

    public static async Task<FakeUpstream> StartAsync(X509Certificate2? certificate = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = null;
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                if (certificate is not null)
                {
                    listen.UseHttps(certificate);
                }
            });
        });

        var app = builder.Build();
        FakeUpstream? upstream = null;
        app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var received = new Received(
                context.Request.Method,
                context.Request.Path + context.Request.QueryString,
                context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                await reader.ReadToEndAsync(context.RequestAborted));
            if (received.Headers.GetValueOrDefault("User-Agent", "").Contains("(startup check)", StringComparison.Ordinal))
            {
                upstream!.Checks.Enqueue(received);
                context.Response.StatusCode = upstream.CheckStatus;
                return;
            }

            upstream!.Requests.Enqueue(received);
            await upstream.Answer(context, received);
        });

        await app.StartAsync();
        upstream = new FakeUpstream(app, certificate is null ? "http" : "https");
        return upstream;
    }

    public static Task JsonAsync(HttpContext context, string body, int status = 200)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/fhir+json";
        return context.Response.WriteAsync(body, context.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
