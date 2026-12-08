using System.Globalization;
using Serilog;
using Serilog.Debugging;
using Serilog.Extensions.Logging;

namespace FireChart.FhirCorsProxy;

internal static class QuietLogging
{
    private const string Sinks = "Serilog:WriteTo";

    // The frameworks log the address of every request at Information
    private static readonly string[] s_frameworks = ["Microsoft", "System", "Yarp"];

    // The sinks are the section Serilog of the configuration, what reaches them is decided here
    public static WebApplicationBuilder AddQuietLogging(this WebApplicationBuilder builder)
    {
        // A sink that fails (a folder without rights, a collector that is down) says so on stderr and the proxy goes on
        SelfLog.Enable(Console.Error);

        builder.Logging.ClearProviders();

        // Read when the host is built, from the configuration as it ends up
        builder.Services.AddSingleton<ILoggerProvider>(services =>
        {
            var all = services.GetRequiredService<IConfiguration>();
            var configuration = new LoggerConfiguration().ReadFrom.Configuration(WithoutDisabledSinks(all));

            // Only a configuration that names no sink at all: sinks that are all switched off stay off
            if (!all.GetSection(Sinks).Exists())
            {
                configuration.WriteTo.Console(formatProvider: CultureInfo.InvariantCulture);
            }

            return new SerilogLoggerProvider(configuration.CreateLogger(), dispose: true);
        });
        builder.Logging.AddQuietFilters();
        return builder;
    }

    // A file over the defaults cannot remove a sink, so it switches one off: "Enabled": false
    private static IConfigurationRoot WithoutDisabledSinks(IConfiguration settings)
    {
        var disabled = settings.GetSection(Sinks)
                               .GetChildren()
                               .Where(sink => bool.TryParse(sink["Enabled"], out var enabled) && !enabled)
                               .Select(sink => sink.Path + ConfigurationPath.KeyDelimiter)
                               .ToList();

        var kept = settings.GetSection("Serilog")
                           .AsEnumerable()
                           .Where(pair => !disabled.Exists(path => (pair.Key + ConfigurationPath.KeyDelimiter).StartsWith(path, StringComparison.OrdinalIgnoreCase)));

        return new ConfigurationBuilder().AddInMemoryCollection(kept).Build();
    }

    // Applied after the configuration, so no setting of an installation turns the request log on
    private static void AddQuietFilters(this ILoggingBuilder logging)
        => logging.Services.PostConfigure<LoggerFilterOptions>(options =>
        {
            options.Rules.Clear();
            options.MinLevel = LogLevel.Information;
            foreach (var category in s_frameworks)
            {
                options.Rules.Add(new LoggerFilterRule(null, category, LogLevel.Warning, null));
            }

            options.Rules.Add(new LoggerFilterRule(null, "Microsoft.Hosting.Lifetime", LogLevel.Information, null));

            // It opens a scope with the path of the request around everything a request logs
            options.Rules.Add(new LoggerFilterRule(null, "Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None, null));

            // It logs a failure of an upstream server with the text of the exception. The proxy logs every one itself, by the kind
            options.Rules.Add(new LoggerFilterRule(null, "Yarp.ReverseProxy.Forwarder", LogLevel.None, null));
        });
}
