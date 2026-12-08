using FireChart.FhirCorsProxy;

var builder = WebApplication.CreateSlimBuilder(args);

builder.Configuration.AddInstallationFile(builder.Environment.ContentRootFileProvider);
builder.AddQuietLogging();

var app = builder.Build();

app.MapGet("/healthz", () => Results.Text("ok"));

await app.RunAsync();
