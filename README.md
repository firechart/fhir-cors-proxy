# FireChart FHIR® CORS Proxy

A small reverse proxy that lets a web application in a browser read a FHIR® server which does not answer cross-origin requests (CORS). You run
it yourself, next to your FHIR server. It was written for [FireChart Browser](https://firechart.org) and works with any browser client of FHIR.

> **Status: in development.** There is no release yet. This page describes what the first release does; the configuration reference comes with
> it.

## Read this first

- **The proxy gives access to the FHIR server to everyone who can reach the proxy, to read and to write.** The check of the `Origin` header stops other web pages in a
  browser and nothing else: a script or `curl` sends any `Origin` it likes. Put the proxy where only the intended users reach it, or keep the
  FHIR server behind its own authorization (the proxy passes the `Authorization` header through).
- **Run it inside your own network.** Patient data passes through the memory of the process. Nobody but you should operate it.
- **It is a way around a setting, and the setting is better.** When you can add the origin of the application to the CORS settings of the FHIR
  server, do that and do not run a proxy.

## When you need it

- The FHIR server cannot be configured for CORS, or you do not administer it.
- A gateway in front of it rejects the preflight `OPTIONS` request or removes the headers.
- The FHIR server speaks plain `http://` inside an intranet and the application is served over `https://` (the browser blocks such requests as
  mixed content). The proxy needs TLS in front of it in that case.

## What it does

- Forwards requests to a fixed list of upstream servers from its configuration. There is no way to name a target in a request.
- Answers the preflight request and adds the CORS headers for the origins listed in its configuration. A wildcard origin is not supported.
- Rewrites addresses. The address of the upstream server in a response (the links of a `Bundle`, `fullUrl`, references, `Location`,
  `Content-Location`) becomes the address of the proxy, and the address of the proxy in a request becomes the address of the upstream server.
  The client keeps talking to the proxy when it follows a link of a response.
- Passes `Authorization` through unchanged. Cookies are not forwarded.
- Forwards every HTTP method, reading and writing alike. What a caller may do is decided by the FHIR server.

The address is replaced as a sequence of bytes in a stream. The proxy does not parse FHIR resources, does not know FHIR releases and does not
hold a whole response in memory. Everything else in a response stays byte for byte as the upstream server sent it.

## What it does not do

- It does not log requests, responses, addresses of requests, query strings, headers or bodies. The log holds the start and the stop of the
  process, errors of the configuration and failures of an upstream server (its configured name, the kind of the failure, the status), and
  nothing of a request.
- It does not store or cache anything.
- It does not authenticate users and does not issue or check tokens.

## Known limits

- A digital signature or a digest over a resource or a `Bundle` (`Bundle.signature`, `Provenance`) no longer matches after the addresses are
  rewritten.
- The address of the upstream server is replaced wherever it stands, also where it is data (an `Identifier.system` that begins with it). The
  replacement in requests is symmetric, so a search by such a value still finds the record.
- Only text is rewritten (`json`, `xml`, `html`, `text`). Other content passes unchanged.

## Configuration

The image has its defaults in `/app/appsettings.json`; leave that file alone. An installation writes only what differs into
`config/proxy.json` beside the application, in the image the volume `/app/config`. The file may hold comments. A value of the file stands
over the defaults, and an environment variable stands over the file (`Section__Key`, two underscores between the levels). A file that
cannot be read stops the proxy at the start with a message that names it.

The reference of the settings and examples (`proxy.json`, a compose file) come with the first release.

## Logs

The log holds the start and the stop of the proxy and its failures, never a request: see *What it does not do*. Where it goes is the section
`Serilog` of `appsettings.json` ([Serilog.Settings.Configuration](https://github.com/serilog/serilog-settings-configuration)). Out of the box:

- the console;
- files `logs/fhir-cors-proxy-<date>.log`, a new one each day, the last 10 kept. In the image the folder is the volume `/app/logs`.

Change it in `config/proxy.json` (see *Configuration*), or by environment variables for single values:

```sh
# 30 days of files
Serilog__WriteTo__File__Args__retainedFileCountLimit=30

# send the log to an OpenTelemetry collector (OTLP over HTTP)
Serilog__WriteTo__OpenTelemetry__Name=OpenTelemetry
Serilog__WriteTo__OpenTelemetry__Args__endpoint=http://collector:4318
Serilog__WriteTo__OpenTelemetry__Args__protocol=HttpProtobuf
Serilog__WriteTo__OpenTelemetry__Args__resourceAttributes__service.name=fhir-cors-proxy
```

The same in `config/proxy.json`:

```json
{
  "Serilog": {
    "WriteTo": {
      "OpenTelemetry": {
        "Name": "OpenTelemetry",
        "Args": {
          "endpoint": "http://collector:4318",
          "protocol": "HttpProtobuf",
          "resourceAttributes": { "service.name": "fhir-cors-proxy" }
        }
      }
    }
  }
}
```

A sink is switched off by `"Enabled": false` in its block (`Serilog__WriteTo__File__Enabled=false`). The levels of the section (`MinimumLevel`) can make the log quieter and cannot
make it log requests: the messages of the web server and of the forwarder below a warning are dropped before any sink sees them. A sink that
fails (a folder without rights, a collector that does not answer) says so on the standard error stream and the proxy keeps working.

## Building

The .NET SDK named in [`global.json`](global.json).

```sh
dotnet build
dotnet test
docker build -t fhir-cors-proxy .
```

## Releases

A release is a tag of the form `1.2.3`. It publishes the image `ghcr.io/firechart/fhir-cors-proxy` for `linux/amd64` and `linux/arm64`
with the tags `1.2.3`, `1.2` and `latest` ([`release.yml`](.github/workflows/release.yml)). The image has no shell and runs as a user without
rights; it listens on port 8080.

## Security

How to report a vulnerability: [SECURITY.md](SECURITY.md). Never put patient data, tokens or the address of a production server into an issue.

## Contributing

[CONTRIBUTING.md](CONTRIBUTING.md).

## License

[Apache-2.0](LICENSE), see [NOTICE](NOTICE). The license grants no rights to the name FireChart or its logos. FHIR® is the registered
trademark of Health Level Seven International (HL7), its use does not constitute endorsement by HL7.
