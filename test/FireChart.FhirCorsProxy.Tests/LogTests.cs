using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace FireChart.FhirCorsProxy.Tests;

public class LogTests
{
    private const string Marker = "Zq7marker";

    [TestCase("/healthz?name=" + Marker)]
    [TestCase("/" + Marker + "/Patient?name=" + Marker)]
    public async Task Nothing_of_a_request_reaches_the_log(string address)
    {
        using var log = new CapturedLog();
        await using var factory = Host(log);
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, UriKind.Relative));
        request.Headers.Add("X-Test", Marker);
        using var response = await client.SendAsync(request);

        Assert.That(log.Lines, Is.Not.Empty, "the capture works: the start of the host is logged");
        Assert.That(log.Lines, Has.None.Contains(Marker));
    }

    // A setting of the installation cannot turn the request log on
    [Test]
    public async Task The_configuration_cannot_turn_the_request_log_on()
    {
        using var log = new CapturedLog();
        await using var factory = Host(log).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/healthz?name=" + Marker, UriKind.Relative));

        Assert.That(log.Lines, Has.None.Contains(Marker));
    }

    private static WebApplicationFactory<Program> Host(CapturedLog log)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(log)));
}
