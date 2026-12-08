# Contributing

## Issues

A bug report or a question is welcome as an issue. Say which version you run, what you expected and what happened.

Never put patient data, tokens, passwords or the address of a production server into an issue, a pull request or a log you attach. Replace
them before you post. A vulnerability is reported privately, see [SECURITY.md](SECURITY.md).

## Pull requests

Open an issue first when the change is more than a fix: the proxy is kept small on purpose, and a feature may be declined for that reason
alone.

A pull request is merged only after its author has signed the Contributor License Agreement (CLA). The maintainer sends it with the first pull
request. It leaves you the copyright of your contribution and allows the copyright holder of the project to license it under other terms as
well.

Before you send it:

- `dotnet build -c Release` and `dotnet test` pass; warnings are errors.
- A change of behaviour comes with a test that fails without it.
- Nothing of a request or a response is written to the log. A new log message names what it holds in its test.
- No new dependency without a word about it in the issue.

## What the project will not take

- Parsing of FHIR resources or anything that depends on a FHIR release.
- A target taken from the request (`?url=`), a wildcard origin, caching, storage.
- Logging of requests or responses, also behind a switch.
