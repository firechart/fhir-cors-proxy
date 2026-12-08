# Security policy

## Reporting a vulnerability

Report it privately: the tab **Security** of this repository, **Report a vulnerability**
([a new advisory](https://github.com/firechart/fhir-cors-proxy/security/advisories/new)). Do not open a public issue for it.

Say which version or commit you ran, how the proxy was configured (without real addresses and secrets) and how to reproduce the problem. Never
include patient data or tokens, in a report or anywhere else in this repository.

You get an answer within a week. A confirmed vulnerability is fixed in a new release and described in an advisory of this repository, with
credit to the reporter unless they ask otherwise.

## Supported versions

The latest release. There is no release yet.

## What is a vulnerability here

- The proxy reaches a server that is not in its configuration.
- Anything of a request or a response (an address, a query string, a header, a body) gets into the log.
- A page of an origin that is not in the configuration reads a response.
- The proxy can be made to stop serving by one request, or to hold a whole response in memory.

That everyone who reaches the proxy reaches the FHIR server behind it is how the proxy works, see *Read this first* in the
[README](README.md).
