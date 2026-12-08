# FireChart FHIR® CORS Proxy

A small reverse proxy that lets a web application in a browser read a FHIR® server which does not answer cross-origin requests (CORS). You run
it yourself, next to your FHIR server. It was written for [FireChart Browser](https://firechart.org) and works with any browser client of FHIR.

## Installation

The image is [`ghcr.io/firechart/fhir-cors-proxy`](https://github.com/firechart/fhir-cors-proxy/pkgs/container/fhir-cors-proxy) for `linux/amd64`
and `linux/arm64`, one tag per [release](https://github.com/firechart/fhir-cors-proxy/releases).

```sh
docker pull ghcr.io/firechart/fhir-cors-proxy
```

[Try it](#try-it) runs it against public test servers, [Configuration](#configuration) points it at your own.

## Contents

- [Installation](#installation)
- [Read this first](#read-this-first)
- [When you need it](#when-you-need-it)
- [What it does](#what-it-does)
- [What it does not do](#what-it-does-not-do)
- [Known limits](#known-limits)
- [Try it](#try-it)
- [Configuration](#configuration)
  - [One server at the root](#one-server-at-the-root)
  - [The subdomains of a domain](#the-subdomains-of-a-domain)
  - [Every origin](#every-origin)
  - [An outbound proxy](#an-outbound-proxy)
  - [TLS](#tls)
  - [SMART on FHIR](#smart-on-fhir)
- [Errors](#errors)
- [Logs](#logs)
  - [OpenTelemetry](#opentelemetry)
- [Troubleshooting](#troubleshooting)
- [Capacity](#capacity)
- [Building](#building)
- [Releases](#releases)
- [Standards](#standards)
- [Security](#security)
- [Contributing](#contributing)
- [License](#license)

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
- Answers the preflight request and adds the CORS headers for the origins listed in its configuration.
- Rewrites addresses. The address of the upstream server in a response (the links of a `Bundle`, `fullUrl`, references, `Location`,
  `Content-Location`) becomes the address of the proxy, and the address of the proxy in a request becomes the address of the upstream server.
  The client keeps talking to the proxy when it follows a link of a response.
- Passes `Authorization` through unchanged. Cookies are not forwarded.
- Forwards every HTTP method, reading and writing alike. What a caller may do is decided by the FHIR server.

- Asks the upstream server for an uncompressed answer and compresses it for the client itself.
- Passes `User-Agent` as the client sent it and names itself in the `Via` header (`1.1 fhir-cors-proxy`) of a request and of an answer.

The address is replaced as a sequence of bytes in a stream. The proxy does not parse FHIR resources, does not know FHIR releases and does not
hold a whole response in memory. Everything else in a response stays byte for byte as the upstream server sent it. There is no limit of size
in either direction: the upstream server decides what is too large. (A text body of a request up to 1 MB is rewritten in memory, so that it
keeps its `Content-Length`, which some servers require; a larger one is streamed.)

An address is replaced only as a whole: `https://fhir.example/fhir` is not found in `https://fhir.example/fhir2`. It is found as it stands,
with the slashes escaped as JSON allows (`https:\/\/`) and percent-encoded as in a query.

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
- Only text is rewritten (`json`, `xml`, `html`, `text`, a form). Other content passes unchanged, and so does a text the upstream server
  compressed although it was asked not to.
- The address of the upstream server is matched as it is written in the configuration, letter for letter: another case of a letter or
  another name of the same host is another address. The default port alone is free: `https://host:443/fhir` and `https://host/fhir`
  (`http://host:80` and `http://host`) are one address, for an upstream server and for `PublicAddress`.
- The path of a request is decoded and encoded again on its way (`%2F` in an id is not kept apart from `/`).

## Try it

[`examples/public-servers.json`](examples/public-servers.json) puts three public FHIR test servers with synthetic data behind the proxy:
HAPI FHIR (`hapi`), SMART Health IT (`smart`) and Firely Server (`firely`). They answer cross-origin requests themselves and need no
proxy; they are there to show what it does. The image itself knows no server: without a configuration the proxy forwards nothing.

From the folder of the repository:

```sh
docker run --rm -p 8080:8080 -v "$PWD/examples/public-servers.json:/app/config/proxy.json:ro" ghcr.io/firechart/fhir-cors-proxy
```

```sh
# a search through the proxy: every address of the answer starts with http://localhost:8080/hapi
curl "http://localhost:8080/hapi/Patient?_count=2"

# what a browser asks before a request with a token, and what the proxy answers
curl -i -X OPTIONS "http://localhost:8080/smart/Patient"   -H "Origin: http://localhost:3000"   -H "Access-Control-Request-Method: GET"   -H "Access-Control-Request-Headers: authorization"

# an error of the proxy itself: no such server
curl -i "http://localhost:8080/nowhere/Patient"
```

In an application register `http://localhost:8080/hapi` as the address of a FHIR server, and put the origin of the application into
`AllowedOrigins` of the file.

## Configuration

The image has its defaults in `/app/appsettings.json`; leave that file alone. An installation writes only what differs into
`config/proxy.json` beside the application, in the image the volume `/app/config`. The file may hold comments. A value of the file stands
over the defaults, and an environment variable stands over the file (`Section__Key`, two underscores between the levels). A file that
cannot be read stops the proxy at the start with a message that names it.

A commented example of the file is [`examples/proxy.json`](examples/proxy.json), an installation with Docker Compose
[`examples/compose.yaml`](examples/compose.yaml). The smallest file that works:

```json
{
  "PublicAddress": "https://fhir-proxy.clinic.example",
  "AllowedOrigins": [ "https://firechart.clinic.example" ],
  "Upstreams": {
    "main": "https://fhir.clinic.example/fhir"
  }
}
```

With it `https://fhir-proxy.clinic.example/main/Patient` is `https://fhir.clinic.example/fhir/Patient`, and the application registers
`https://fhir-proxy.clinic.example/main` as the address of its FHIR server.

| Setting | What it is |
|---|---|
| `PublicAddress` | The address the browsers reach the proxy at, also behind a load balancer. It is written into answers in place of the address of the upstream server. Never taken from a request. |
| `CheckPublicAddress` | `false` switches off the check of `PublicAddress` at the start, for a host that cannot reach its own public address. By default `true`, see *Logs*. |
| `AllowedOrigins` | The origins of the web applications that may use the proxy from a browser (`https://host` or `https://host:port`), each written whole. `https://*.clinic.example` allows the subdomains of a domain, see *The subdomains of a domain* below. `"*"` alone allows every origin, see *Every origin* below. A request without an `Origin` header, of a script, is forwarded. |
| `Timeout` | How long an upstream server may be silent, `hh:mm:ss`. By default `00:05:00`. It counts from the last part of an answer: an answer that keeps coming is not cut. `00:00:00` switches it off. |
| `Upstreams:<name>` | An upstream server. The name is the first part of the address at the proxy: letters, digits, `.`, `_`, `-`. The value is its address or the settings below. The name `/` is the server at the root of the proxy, see *One server at the root* below. |
| `Upstreams:<name>:Address` | The base address of the server, `http://` or `https://`. Also one exact address, the token endpoint of an authorization server. |
| `Upstreams:<name>:CertificateAuthority` | A PEM file with the authority that issued the certificate of this server. Trusted for this server only. |
| `Upstreams:<name>:CertificateSha256` | The SHA-256 fingerprint of the certificate of this server, for a self-signed one. Exactly this certificate is accepted; a renewed one needs the new value. |
| `Upstreams:<name>:Timeout` | The timeout of this server instead of the common one. |
| `Upstreams:<name>:Redirect` | `true` for a page the browser opens itself, the authorization endpoint of SMART: the proxy sends the browser on to it and forwards nothing. See *SMART on FHIR*. |
| `KeepAddresses` | Addresses under an upstream server that stay as they are in an answer: a page the browser opens itself. |
| `Kestrel` | The web server of .NET: [endpoints, the certificate](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints) and [limits](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/options). |
| `Serilog` | The log, see *Logs*. |

The certificate of an upstream server is checked always, and there is no setting that switches the check off. Without
`CertificateAuthority` and `CertificateSha256` it is checked against the root certificates of the image.

An outbound proxy of the network is taken from the environment variables `HTTPS_PROXY` and `NO_PROXY`, as .NET does: see *An outbound
proxy* below.

### One server at the root

An upstream server named `/` answers at the address of the proxy itself, without a name in the address:

```json
"Upstreams": {
  "/": "https://fhir.clinic.example/fhir",
  "token": "https://sso.clinic.example/oauth2/token"
}
```

With it `https://fhir-proxy.clinic.example/Patient` is `https://fhir.clinic.example/fhir/Patient`, and the application registers
`https://fhir-proxy.clinic.example` as the address of its FHIR server. It takes the same settings as any other server.

The other servers keep their names, and a name is looked for first: `/token` above is the token endpoint, and `/healthz` is the health
address of the proxy. An address of the FHIR server that begins with such a name cannot be reached through the proxy, so choose names the
server does not use. The types of FHIR begin with a capital letter, an operation with `$` and a parameter of the system with `_`, so a name
in small letters is safe with a server that serves FHIR alone at its address. The one exception is `metadata`, the capability statement:
the proxy does not start with a server named so beside a server at the root.

With a server at the root the proxy never answers `unknown-upstream`: an address without a name it knows goes to that server.

### The subdomains of a domain

A star in place of the first label of the host allows every origin that has one label there:

```jsonc
"AllowedOrigins": [
  "https://*.clinic.example",   // https://firechart.clinic.example, https://lite.clinic.example
  "https://clinic.example"      // the domain itself is not under the pattern
]
```

The scheme and the port are as written: `https://*.clinic.example` allows neither `http://app.clinic.example` nor
`https://app.clinic.example:8443` (that one is `https://*.clinic.example:8443`). The star is one label, so `https://a.b.clinic.example`
is not allowed, and it stands nowhere else: `https://app.*.example`, `https://*clinic.example` and `https://*.org` stop the proxy at
its start.

Every subdomain is allowed, also one that is forgotten or handed to a service of somebody else: a page there can use the proxy.
Where the applications are few, list them.

### Every origin

> **Supported and not recommended.** `"AllowedOrigins": [ "*" ]` lets a page of any site use the proxy from a browser.

The proxy passes the `Authorization` header and stands inside your network. With `"*"` any page a person of the organization opens in a
browser that reaches the proxy, a page of a stranger too, can call the FHIR servers behind it: everything of a server that asks for no
token, and with a token whatever that page has got hold of. The list of origins is the only thing between such a page and the proxy.

Use it for a stand with synthetic data, or where the proxy is reached by nobody but the developers. For patient data list the origins of
the applications. The proxy writes a warning into its log at every start while `"*"` is set, and it answers with the origin of the
request, never with `*` itself.

### An outbound proxy

Where the network reaches the internet only through a corporate proxy, the container gets its address in `HTTPS_PROXY` (`HTTP_PROXY`
for an upstream server at `http://`) and in `NO_PROXY` the servers it reaches directly:

```yaml
services:
  fhir-cors-proxy:
    environment:
      HTTPS_PROXY: http://proxy.clinic.example:3128
      NO_PROXY: .clinic.example,10.20.0.0/16,localhost
```

`NO_PROXY` is a list separated by commas, read by .NET:

| Entry | What goes directly |
|---|---|
| `.clinic.example` | The domain and every host under it: `clinic.example`, `fhir.clinic.example`, `a.b.clinic.example`. |
| `clinic.example` | That host alone. |
| `10.20.30.40` | That address alone. |
| `10.20.0.0/16` | The addresses of the network, for a server reached by its IP address. |

A star is no pattern here: `*.clinic.example` matches nothing, write `.clinic.example`. A name is compared as it stands in the address
of the upstream server and is not resolved: a server configured by its name is not found by the network of its address.

Put the FHIR servers inside the network and the OpenTelemetry collector there, and the public address of the proxy itself when the
check at the start should reach it without the corporate proxy.

### TLS

Without the section `Kestrel` the proxy listens on port 8080 without TLS, for a load balancer, an ingress or a tunnel that has the
certificate. The proxy serves TLS itself when `Kestrel` has an endpoint with a certificate:

```jsonc
"PublicAddress": "https://fhir-proxy.clinic.example:8443",

"Kestrel": {
  "Endpoints": {
    "Https": {
      "Url": "https://*:8443",
      "Certificate": {
        "Path": "certs/proxy.pem",
        "KeyPath": "certs/proxy.key"
      }
    }
  }
}
```

- `Url` is the port inside the container, of your choice; publish it (`-p 8443:8443`, or `-p 443:8443` and no port in
  `PublicAddress`). The endpoint replaces port 8080: for both, add a second endpoint `"Http": { "Url": "http://*:8080" }`.
- `Path` is the certificate in PEM, followed in the same file by the intermediate certificates of its chain (the `fullchain.pem` of
  Let's Encrypt and the like). `KeyPath` is its private key in PEM. Paths are relative to the application: mount the folder at
  `/app/certs`, read only.
- The key must be readable by the user of the image (uid 1654): `chown 1654 proxy.key && chmod 400 proxy.key` on the host. A key
  nobody else may read and the container cannot read either stops the proxy at its start.
- An encrypted key takes `"Password"` beside `KeyPath`. Keep it out of the file: the environment variable
  `Kestrel__Endpoints__Https__Certificate__Password`. Every setting of the section has such a variable
  (`Kestrel__Endpoints__Https__Url`, `...__Certificate__Path`).
- A PKCS#12 file (`.pfx`, `.p12`) is `"Path"` and `"Password"` without `KeyPath`.
- Restart the container after you replace the certificate.

Check it from another machine:

```bash
curl -i https://fhir-proxy.clinic.example:8443/healthz
openssl s_client -connect fhir-proxy.clinic.example:8443 -servername fhir-proxy.clinic.example </dev/null | openssl x509 -noout -subject -issuer -dates
```

The browsers of the users must trust the certificate: a request from a page to a proxy with a certificate the browser does not trust
fails without a question to the user. A certificate of the organization's own authority works where that authority is installed on
the workstations. The check of `PublicAddress` at the start does not refuse such a certificate: the image does not know that
authority, so the proxy says that the address reaches it and that the browsers must trust the certificate. An expired certificate
and one of another host name are warnings there: no browser accepts them.

Everything else of the endpoint (the protocols of TLS, client certificates, HTTP/2) is in the
[documentation of Kestrel](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints). Whatever stands in front
of the proxy writes its own log: switch its request log off or keep the query string out of it.

### SMART on FHIR

A SMART sign-in has three addresses, and each needs its own line in `Upstreams`:

```json
"Upstreams": {
  "main":      "https://fhir.clinic.example/fhir",
  "token":     "https://sso.clinic.example/oauth2/token",
  "authorize": { "Address": "https://sso.clinic.example/oauth2/authorize", "Redirect": true }
}
```

- **The FHIR server.** The proxy replaces the two addresses below in its `/metadata` and `.well-known/smart-configuration`.
- **The token endpoint.** A browser calls it as well, so it needs CORS too: an upstream of its own with its exact address.
- **The authorization endpoint**, with `"Redirect": true`. It is a page the browser opens itself, so nothing of it passes through the
  proxy: the proxy answers with a redirect (302) to the real page. On the way it puts the address of the FHIR server back into the
  query. The application names the FHIR server as it knows it, by the address of the proxy (the parameter `aud`), and an authorization
  server that checks this value refuses a sign-in with any other address than its own.

Leave the third line out only where the authorization server does not check `aud`; when its page lies under the address of the FHIR
server, list it in `KeepAddresses` then, so that it stays as it is.

A launch from an EHR (`iss`) names the FHIR server by its real address, which the application does not know: register the application
for a standalone sign-in through the proxy.

## Errors

An error of the upstream server passes as it is: its status, its headers and its body, with the CORS headers added, so that the application
can read it. An error of the proxy itself is an `OperationOutcome` (JSON, or XML when the request accepts only that) and carries the header
`X-Cors-Proxy-Error`, which tells it from an error of the upstream server:

| `X-Cors-Proxy-Error` | Status | When |
|---|---|---|
| `unknown-upstream` | 404 | No upstream server has the name in the address, and none is at the root. |
| `upstream-unreachable` | 502 | The upstream server cannot be reached or dropped the connection. |
| `upstream-tls` | 502 | The certificate of the upstream server is refused; the log says why. |
| `upstream-timeout` | 504 | The upstream server was silent for longer than `Timeout`. |
| `redirect-only` | 405 | An address with `Redirect` was asked by another method than `GET`. |
| `proxy-failed` | 500 | A failure inside the proxy; the log has its kind. |
| `origin-not-allowed` | 403 | The origin is not in `AllowedOrigins`. No CORS headers and no body: the browser reports a CORS error, and nothing is sent to an upstream server. |

The text of an error names the upstream server by its name of the configuration, never its address. When an answer breaks off after its
status went out, the proxy cuts the connection.

## Logs

The log holds the start and the stop of the proxy and its failures, never a request: see *What it does not do*. Where it goes is the section
`Serilog` of `appsettings.json` ([Serilog.Settings.Configuration](https://github.com/serilog/serilog-settings-configuration)). Out of the box:

- the console;
- files `logs/fhir-cors-proxy-<date>.log`, a new one each day, the last 10 kept. In the image the folder is the volume `/app/logs`.

At its start the proxy asks every upstream server once (a `HEAD` of its address, 10 seconds at most) and says in the log what it found:

```text
[INF] Upstream 'main' is reachable
[WRN] Upstream 'lab': the TLS certificate is refused, the certificate is not issued by a trusted authority
[WRN] Upstream 'lab' cannot be used: its TLS certificate is refused. See CertificateAuthority and CertificateSha256
[WRN] Upstream 'old' cannot be reached at the start: HttpRequestException < SocketException:ConnectionRefused. The proxy will keep trying with every request
```

Any answer of the server counts as reachable, an error too: the check is about the way to the server and its certificate. The proxy
starts whatever the check finds, and nothing is checked again later. The request names itself in `User-Agent`
(`fhir-cors-proxy/<version> (startup check)`), so the log of the FHIR server tells it from a request of a client.

Once it listens, the proxy also asks itself at `PublicAddress` (its health address, three tries, 10 seconds each) and looks for
itself in the answer:

```text
[INF] Public address https://fhir-proxy.clinic.example reaches this proxy
[INF] Public address https://fhir-proxy.clinic.example reaches this proxy. Its TLS certificate is of an authority the proxy does not know (self-signed, or of your own authority): the browsers of the users must trust it
[WRN] Public address https://fhir-proxy.clinic.example reaches this proxy, but its TLS certificate is expired or not valid yet: the browsers refuse it. Replace the certificate
[WRN] Public address https://fhir-proxy.clinic.example reaches this proxy, but its TLS certificate is of another host name: the browsers refuse it. Check PublicAddress and the names of the certificate
[WRN] Public address https://fhir-proxy.clinic.example is answered (200), but not by this proxy: it leads to another service, or to another instance behind a load balancer. Check PublicAddress and the route to this proxy
[WRN] Public address https://fhir-proxy.clinic.example cannot be reached from the proxy itself: HttpRequestException < SocketException:HostNotFound. Expected where the host cannot reach its own public address (NAT, split DNS, no way out): then set CheckPublicAddress to false. Else check PublicAddress and its DNS name
```

The proxy knows itself by a random value made at its start, which its health address answers in the header `X-Cors-Proxy-Instance`.
The check is a hint, never a condition: the proxy runs whatever it finds. The certificate at the address is looked at and never refused: nothing
secret is sent, and whether a certificate of your own authority is trusted is decided by the browsers. A host often cannot reach its own public address although
the browsers can, and behind a load balancer the answer may come from another instance of the proxy: in both cases the warning is
expected, and `"CheckPublicAddress": false` switches the check off.

Change where the log goes in `config/proxy.json` (see *Configuration*), or by environment variables for single values:

```sh
# 30 days of files
Serilog__WriteTo__File__Args__retainedFileCountLimit=30

# no files
Serilog__WriteTo__File__Enabled=false
```

### OpenTelemetry

The proxy can send its log to an OpenTelemetry collector by OTLP
([Serilog.Sinks.OpenTelemetry](https://github.com/serilog/serilog-sinks-opentelemetry)). It is switched off out of the box. The log is
all it sends: the same records as the console and the files, so nothing of a request. There are no traces and no metrics, since a trace
of a request would hold its address.

Switch it on and name the collector:

```sh
Serilog__WriteTo__OpenTelemetry__Enabled=true
Serilog__WriteTo__OpenTelemetry__Args__endpoint=http://collector:4318
```

The same in `config/proxy.json`, with what else can be set:

```json
{
  "Serilog": {
    "WriteTo": {
      "OpenTelemetry": {
        "Enabled": true,
        "Args": {
          "endpoint": "https://collector.clinic.example:4318",
          "protocol": "HttpProtobuf",
          "headers": { "Authorization": "Bearer <token of the collector>" },
          "resourceAttributes": {
            "service.name": "fhir-cors-proxy",
            "deployment.environment": "production"
          }
        }
      }
    }
  }
}
```

| Setting of `Args` | What it is |
|---|---|
| `endpoint` | The address of the collector. By default `http://localhost:4318`. With `HttpProtobuf` the proxy posts to `/v1/logs` under it. |
| `protocol` | `HttpProtobuf` (by default, the port 4318 of a collector) or `Grpc` (the port 4317). |
| `headers` | Headers of every export, for a collector that asks for a token. Keep such a file readable by the proxy only. |
| `resourceAttributes` | What the records are found by in the backend. `service.name` is `fhir-cors-proxy` by default; give each instance its own when there are several. |

#### gRPC

The other protocol of OTLP. Set `protocol` to `Grpc` and point `endpoint` at the gRPC port of the collector, 4317 by default:

```sh
Serilog__WriteTo__OpenTelemetry__Enabled=true
Serilog__WriteTo__OpenTelemetry__Args__protocol=Grpc
Serilog__WriteTo__OpenTelemetry__Args__endpoint=http://collector:4317
```

```json
{
  "Serilog": {
    "WriteTo": {
      "OpenTelemetry": {
        "Enabled": true,
        "Args": {
          "protocol": "Grpc",
          "endpoint": "http://collector:4317"
        }
      }
    }
  }
}
```

The address is the collector alone, without a path. `http://` is gRPC without TLS (HTTP/2 in clear text), for a collector in the same
network; `https://` is gRPC over TLS. `headers` and `resourceAttributes` work as with `HttpProtobuf`. Take `HttpProtobuf` when something
between the proxy and the collector (a load balancer, an ingress) does not pass HTTP/2.

#### The certificate of the collector

The certificate of a collector at `https://` is checked against the root certificates of the container. The settings
`CertificateAuthority` and `CertificateSha256` are for upstream servers only: for a collector with a certificate of the organization's
own authority give the container a file with all the roots it needs (`SSL_CERT_FILE`, it replaces the roots of the image), or keep the
collector on `http://` inside the network.

The records are sent in batches every few seconds, and the last ones when the proxy stops. A collector that does not answer costs the
records of that time: they are not kept for later, and the console and the files have them.

A sink is switched off by `"Enabled": false` in its block. The levels of the section (`MinimumLevel`) can make the log quieter and cannot
make it log requests: the messages of the web server and of the forwarder below a warning are dropped before any sink sees them. A sink that
fails (a folder without rights, a collector that does not answer) says so on the standard error stream and the proxy keeps working.

## Troubleshooting

Start with the log of the proxy: it names every problem of the configuration and of an upstream server. In a browser, look at the answer
in the developer tools: an error of the proxy itself has the header `X-Cors-Proxy-Error` (see *Errors*), an error without it came from
the FHIR server.

**The proxy does not start.** It prints what is wrong with the configuration on the standard error stream and exits with code 1
(`docker logs`). Every wrong setting is named at once. Of a file that is not JSON it says only that, with the name of the file: check its commas
and braces.

**"No upstream server is configured".** The proxy did not find `config/proxy.json`: check that the file is mounted at
`/app/config/proxy.json`, as a file and not as a folder, and that the user of the image (uid 1654) may read it.

**"Upstream ... cannot be reached at the start".** The kind in the message says why:

- `SocketException:HostNotFound`: the name of the server is not known inside the container. Check the DNS of the container.
- `SocketException:ConnectionRefused`: nothing listens there. Inside a container `localhost` is the container itself: use the name of
  the service or of the host.
- "did not answer in 10 s": a firewall drops the connection, or the request went to a corporate proxy that cannot reach the server.

**The network reaches the internet only through a corporate proxy.** The proxy honours `HTTPS_PROXY`, `HTTP_PROXY` and `NO_PROXY` of its
container. A FHIR server on the internet needs `HTTPS_PROXY`. A FHIR server inside the network must then be in `NO_PROXY`, or the request
goes out to the corporate proxy and fails there; a star is no pattern there, see *An outbound proxy*. The same holds for an OpenTelemetry collector. A corporate proxy that opens TLS presents
a certificate of its own authority: give it as `CertificateAuthority` of the upstream server.

**"The TLS certificate is refused".** The reason follows in the same line:

- "not issued by a trusted authority": the server has a certificate of the organization's own authority. Set `CertificateAuthority` to
  a PEM file with that authority (the root, not the certificate of the server), or `CertificateSha256` for a self-signed one.
- "is for another host name": write the address in `Upstreams` with the name the certificate is issued for, not with an IP address.
- "expired or not valid yet": renew the certificate, and check the clock of the host.
- "is not the one of CertificateSha256": the server got a new certificate. Take the new fingerprint:
  `openssl s_client -connect host:443 </dev/null | openssl x509 -noout -fingerprint -sha256`

**The browser reports a CORS error.** The answer is 403 with `X-Cors-Proxy-Error: origin-not-allowed`: the origin of the page is not in
`AllowedOrigins`. It must match exactly, with the scheme and the port (`http://localhost:5173` is not `http://localhost`), or a pattern of a subdomain. The start of
the log lists the origins the proxy allows. A page opened from a file has the origin `null`.

**The browser blocks the request before it is sent.** A page at `https://` may not call a proxy at `http://` (mixed content): give the
proxy TLS, see *TLS*. A public page that calls a proxy in a private network may be asked for a permission by the browser.

**The links of an answer lead to the wrong place.** They are built from `PublicAddress`: it must be the address the browser uses, with
the scheme and the port, also behind a load balancer. The log of the start says whether that address leads back to the proxy.

**"Public address ... is answered, but not by this proxy".** Something else answers there: another service at that name, a page of
the reverse proxy or of the tunnel, a redirect from `http` to `https` (then `PublicAddress` is the `https` one), or the proxy published
under a path that `PublicAddress` does not have. With several instances behind a load balancer the answer of another instance says
the same and is no fault.

**"Public address ... cannot be reached from the proxy itself".** If the browsers reach the proxy, the host cannot reach its own
public address, which is common: set `"CheckPublicAddress": false`. If they do not, the kind in the message says why, as for an
upstream server below; a refused certificate is the certificate in front of the proxy.

**The links of an answer still lead to the FHIR server.** The server writes its address differently from `Upstreams`: another host
name, `http` in place of `https`, a port. Look at `Bundle.link` of an answer taken from the server directly and configure the address
exactly as it stands there.

**502 or 504.** With `X-Cors-Proxy-Error` it is the proxy (`upstream-unreachable`, `upstream-tls`, `upstream-timeout`) and the log has a
line for it. Without the header it is the FHIR server or a gateway in front of it. For a slow query raise `Timeout`. A load balancer in
front of the proxy has timeouts and limits of size of its own.

**401 from the FHIR server.** The proxy passes `Authorization` unchanged, so the token is the question: its scopes, its lifetime, the
server it was issued for.

**The SMART sign-in does not complete.** "Bad audience", `invalid_request` or the like on the page of the authorization server: it got
the address of the proxy as `aud`. Give the authorization endpoint a line with `"Redirect": true`. A CORS error at the exchange of the
code: the token endpoint needs a line of its own. See *SMART on FHIR*.

**No log files.** The volume at `/app/logs` must be writable by the user of the image (uid 1654). The proxy says so on the standard
error stream and keeps working.

**"Overriding address(es) 'http://*:8080'" in the log.** Harmless: an endpoint of the section `Kestrel` replaces the default port of
the image.

## Capacity

The proxy has no settings of its own for load, and none is needed to start with.

- It keeps no state: run as many instances as you need behind a load balancer, all with the same `PublicAddress`.
- Answers and large requests pass as streams, so memory does not grow with their size. A text body of a request up to 1 MB is held whole
  while it is sent. Limit the memory by the limit of the container: .NET sizes itself by it.
- The work is the compression of answers for the client and the search for addresses in them, both by the processor. Expect the processor
  to be the limit, and the FHIR server behind the proxy to be slower than the proxy.
- There is no limit of connections, neither from clients nor to an upstream server. A connection to an upstream server is replaced after
  5 minutes, so that a new address of that server in DNS is taken up without a restart.
- What the web server of .NET can limit (connections, the size of a request, the rates) is the section `Kestrel`, see *Configuration*.

The proxy has not been measured under load yet: there are no figures of requests per second to promise.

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

The image is signed with [cosign](https://docs.sigstore.dev/cosign/) by the release workflow of this repository, without a key: the
signature proves that the image was built by that workflow from a tag of this repository. Check it before you run a version:

```sh
cosign verify ghcr.io/firechart/fhir-cors-proxy:1.2.3 \
  --certificate-identity-regexp '^https://github\.com/firechart/fhir-cors-proxy/\.github/workflows/release\.yml@refs/tags/' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com
```

Pin the image by the digest the check prints (`ghcr.io/firechart/fhir-cors-proxy@sha256:...`), so that a tag moved later does not change
what you run.

## Standards

The proxy is an intermediary in the sense of the HL7 implementation guide
[Hybrid / Intermediary Exchange](https://hl7.org/fhir/us/exchange-routing/STU1/index.html), which describes a server that stands in front
of a FHIR server, forwards the requests of a client and rewrites the addresses of that server in what comes back. The proxy does that part
of the guide and claims no conformance to it.

## Security

How to report a vulnerability: [SECURITY.md](SECURITY.md). Never put patient data, tokens or the address of a production server into an issue.

## Contributing

[CONTRIBUTING.md](CONTRIBUTING.md).

## License

[Apache-2.0](LICENSE), see [NOTICE](NOTICE). The license grants no rights to the name FireChart or its logos. FHIR® is the registered
trademark of Health Level Seven International (HL7), its use does not constitute endorsement by HL7.
