using FireChart.FhirCorsProxy.Settings;

namespace FireChart.FhirCorsProxy;

internal static partial class Startup
{
    // What the proxy serves, in its log at the start: the configuration, nothing of a request
    public static void Report(ILogger log, ProxySettings settings)
    {
        if (settings.Upstreams.Count == 0)
        {
            NoUpstreams(log, InstallationSettings.File);
            return;
        }

        var upstreams = string.Join(", ", settings.Upstreams.Select(upstream => $"{upstream.Name} -> {upstream.Address}{(upstream.Redirect ? " (redirect)" : "")}"));
        Serving(log, settings.PublicAddress, upstreams);
        if (settings.AllowsAnyOrigin)
        {
            AnyOrigin(log);
        }
        else if (settings.AllowedOrigins.Count == 0)
        {
            NoOrigins(log);
        }
        else
        {
            var origins = string.Join(", ", settings.AllowedOrigins);
            Origins(log, origins);
        }
    }

    // A wrong configuration is told in one message without a stack trace
    public static string? ConfigurationError(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is ProxySettingsException settings)
            {
                return settings.Message;
            }

            if (e is InvalidDataException or FormatException)
            {
                return $"The configuration of the proxy cannot be read: {e.Message} {e.InnerException?.Message}";
            }
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No upstream server is configured: the proxy answers 404 to everything. See {File}")]
    private static partial void NoUpstreams(ILogger log, string file);

    [LoggerMessage(Level = LogLevel.Information, Message = "Serving at {PublicAddress}: {Upstreams}")]
    private static partial void Serving(ILogger log, string publicAddress, string upstreams);

    [LoggerMessage(Level = LogLevel.Information, Message = "Allowed origins: {Origins}")]
    private static partial void Origins(ILogger log, string origins);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Every origin is allowed (AllowedOrigins has '*'): a page of any site opened in a browser that reaches the proxy can use it. List the origins of the applications instead")]
    private static partial void AnyOrigin(ILogger log);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No origin is allowed (AllowedOrigins): no page in a browser can use the proxy")]
    private static partial void NoOrigins(ILogger log);
}
