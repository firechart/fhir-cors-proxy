using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;

namespace FireChart.FhirCorsProxy;

internal static class InstallationSettings
{
    // The file of an installation, beside the application: only what differs from appsettings.json
    public const string File = "config/proxy.json";

    // Over appsettings.json, under the environment variables
    public static void AddInstallationFile(this ConfigurationManager configuration, IFileProvider files)
    {
        var source = new JsonConfigurationSource
        {
            FileProvider = files,
            Path = File,
            Optional = true,
            ReloadOnChange = false
        };

        var sources = ((IConfigurationBuilder)configuration).Sources;
        // The last one: the host puts its own prefixed variables before appsettings.json
        var environment = sources.ToList().FindLastIndex(existing => existing is EnvironmentVariablesConfigurationSource);
        sources.Insert(environment < 0 ? sources.Count : environment, source);
    }
}
