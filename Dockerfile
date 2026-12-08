# syntax=docker/dockerfile:1

# The build runs on the platform of the builder and publishes for the target one, so no emulation is needed
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
ARG VERSION=0.0.0-local
WORKDIR /source

COPY . .
RUN dotnet publish src/FireChart.FhirCorsProxy/FireChart.FhirCorsProxy.csproj \
    -c Release -a $TARGETARCH -o /app \
    -p:MinVerVersionOverride=$VERSION \
    && mkdir /logs

# No shell and no package manager, a user without rights
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled AS final
WORKDIR /app
COPY --from=build /app .
COPY LICENSE NOTICE ./

# The only folder the process may write: the log files of appsettings.json
COPY --from=build --chown=$APP_UID:$APP_UID /logs ./logs
VOLUME /app/logs

EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "FireChart.FhirCorsProxy.dll"]
