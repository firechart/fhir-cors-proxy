using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

// The sinks of the configuration: what an installation finds in its log files
public class LogFileTests
{
    private const string Marker = "Zq7marker";
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("fhir-cors-proxy-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task The_file_holds_the_start_of_the_proxy_and_nothing_of_a_request()
    {
        var log = await LogOfARequestAsync();

        Assert.That(log, Does.Contain("Application started"));
        Assert.That(log, Does.Not.Contain(Marker));
    }

    [Test]
    public async Task The_levels_of_the_configuration_cannot_turn_the_request_log_on()
    {
        var log = await LogOfARequestAsync(
            ("Serilog:MinimumLevel:Default", "Verbose"),
            ("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Verbose"),
            ("Logging:LogLevel:Microsoft.AspNetCore", "Trace"));

        Assert.That(log, Does.Contain("Application started"));
        Assert.That(log, Does.Not.Contain(Marker));
    }

    [Test]
    public async Task A_sink_is_switched_off_by_its_setting()
    {
        await RequestAsync(("Serilog:WriteTo:File:Enabled", "false"));

        Assert.That(Directory.GetFiles(_folder), Is.Empty);
    }

    private async Task<string> LogOfARequestAsync(params (string Key, string Value)[] settings)
    {
        await RequestAsync(settings);

        var files = Directory.GetFiles(_folder);
        Assert.That(files, Has.Length.EqualTo(1), "the file sink of the configuration wrote into the folder of the test");
        return await File.ReadAllTextAsync(files[0]);
    }

    private async Task RequestAsync(params (string Key, string Value)[] settings)
    {
        // Not UseSetting: it gives every parent section an empty value, which Serilog reads as a sink without a name
        var values = settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value);
        values["Serilog:WriteTo:File:Args:path"] = Path.Combine(_folder, "proxy-.log");

        await using (var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(values))))
        {
            using var client = factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/{Marker}/Patient?name={Marker}", UriKind.Relative));
            request.Headers.Add("X-Test", Marker);
            using var response = await client.SendAsync(request);
        }
    }
}
