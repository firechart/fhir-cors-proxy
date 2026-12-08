using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class InstallationSettingsTests
{
    private const string Prefix = "FCPTEST_";
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("fhir-cors-proxy-").FullName;

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable(Prefix + "Second", null);
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void The_file_of_the_installation_is_over_the_defaults_and_under_the_environment()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "config"));
        File.WriteAllText(
            Path.Combine(_folder, InstallationSettings.File),
            """
            {
              // a comment is allowed
              "First": "file",
              "Second": "file"
            }
            """);
        Environment.SetEnvironmentVariable(Prefix + "Second", "environment");

        using var configuration = Configuration();

        Assert.That(configuration["First"], Is.EqualTo("file"));
        Assert.That(configuration["Second"], Is.EqualTo("environment"));
        Assert.That(configuration["Third"], Is.EqualTo("default"));
    }

    [Test]
    public void Without_the_file_the_defaults_stand()
    {
        using var configuration = Configuration();

        Assert.That(configuration["First"], Is.EqualTo("default"));
    }

    private ConfigurationManager Configuration()
    {
        // As the host orders them: its own prefixed variables, the defaults, the variables of the installation
        var configuration = new ConfigurationManager();
        configuration.AddEnvironmentVariables("FCPTEST_HOST_");
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["First"] = "default",
            ["Second"] = "default",
            ["Third"] = "default"
        });
        configuration.AddEnvironmentVariables(Prefix);

        using var files = new PhysicalFileProvider(_folder);
        configuration.AddInstallationFile(files);
        return configuration;
    }
}
