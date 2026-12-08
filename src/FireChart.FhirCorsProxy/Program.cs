using FireChart.FhirCorsProxy;
using FireChart.FhirCorsProxy.Forwarding;
using FireChart.FhirCorsProxy.Settings;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Server.Kestrel.Core;

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Configuration.AddInstallationFile(builder.Environment.ContentRootFileProvider);
    builder.AddQuietLogging();

    builder.Services.AddSingleton(services => ProxySettings.Read(services.GetRequiredService<IConfiguration>(), builder.Environment.ContentRootPath));
    builder.Services.AddSingleton<Upstreams>();
    builder.Services.AddSingleton<ProxyHandler>();
    builder.Services.AddHttpForwarder();
    builder.Services.AddHostedService<UpstreamCheck>();
    builder.Services.AddSingleton(ProxyInstance.New());
    builder.Services.AddHostedService<PublicAddressCheck>();

    // A body is streamed to the upstream server, which decides what is too large. The section Kestrel of an installation stands over it
    builder.Services.Configure<KestrelServerOptions>(options =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxRequestBodySize = null;
    });
    builder.Services.Configure<KestrelServerOptions>(builder.Configuration.GetSection("Kestrel"));

    // The upstream server is asked for plain text, so the answer is compressed here
    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = true;
        options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/fhir+json", "application/fhir+xml", "application/x-ndjson"]);
    });

    var app = builder.Build();

    var settings = app.Services.GetRequiredService<ProxySettings>();
    Startup.Report(app.Logger, settings);

    app.UseResponseCompression();
    var instance = app.Services.GetRequiredService<ProxyInstance>();
    app.MapGet("/" + ProxySettings.HealthPath, (HttpContext context) =>
    {
        // The check of PublicAddress at the start knows this proxy by it
        context.Response.Headers[ProxyInstance.Header] = instance.Id;
        return Results.Text("ok");
    });
    app.Map("/{**path}", app.Services.GetRequiredService<ProxyHandler>().HandleAsync);

    await app.RunAsync();
    return 0;
}
catch (Exception e) when (Startup.ConfigurationError(e) is { } message)
{
    await Console.Error.WriteLineAsync(message);
    return 1;
}
