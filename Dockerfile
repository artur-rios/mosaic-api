# syntax=docker/dockerfile:1

# Build stage: publishes the server. The sdk and aspnet tags are pinned to an exact patch and digest, so a rebuild
# gets the same toolchain and runtime until someone (or Renovate) bumps them on purpose. global.json is not copied
# in: the SDK the image carries is the one it builds with.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /source

# Central package management and the shared build settings: restore cannot evaluate a project without them. Copied
# with the project files, before the sources, so a source-only change keeps the restore layer.
COPY Directory.Packages.props Directory.Build.shared.props ./
COPY src/Directory.Build.props src/

COPY src/Presentation/ArturRios.Mosaic.WebApi/ArturRios.Mosaic.WebApi.csproj src/Presentation/ArturRios.Mosaic.WebApi/
COPY src/Application/ArturRios.Mosaic.Command/ArturRios.Mosaic.Command.csproj src/Application/ArturRios.Mosaic.Command/
COPY src/Application/ArturRios.Mosaic.Query/ArturRios.Mosaic.Query.csproj src/Application/ArturRios.Mosaic.Query/
COPY src/Application/ArturRios.Mosaic.Shared/ArturRios.Mosaic.Shared.csproj src/Application/ArturRios.Mosaic.Shared/
COPY src/Domain/ArturRios.Mosaic.Domain/ArturRios.Mosaic.Domain.csproj src/Domain/ArturRios.Mosaic.Domain/
COPY src/Infrastructure/ArturRios.Mosaic.Data/ArturRios.Mosaic.Data.csproj src/Infrastructure/ArturRios.Mosaic.Data/
COPY src/Infrastructure/ArturRios.Mosaic.Infrastructure/ArturRios.Mosaic.Infrastructure.csproj src/Infrastructure/ArturRios.Mosaic.Infrastructure/
RUN dotnet restore src/Presentation/ArturRios.Mosaic.WebApi/ArturRios.Mosaic.WebApi.csproj

COPY src/ src/

RUN dotnet publish src/Presentation/ArturRios.Mosaic.WebApi/ArturRios.Mosaic.WebApi.csproj \
        --configuration Release --no-restore --output /app

# Runtime stage. The server applies its own migrations (`--migrate`), so the runtime image needs no SDK and no
# migrations bundle.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS final
WORKDIR /app

# curl is for the container health check alone: the runtime image ships neither curl nor wget, and without one Compose
# cannot tell a started container from a ready one.
RUN apt-get update \
    && apt-get install --yes --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app .
COPY docker/entrypoint.sh /usr/local/bin/entrypoint.sh
RUN chmod +x /usr/local/bin/entrypoint.sh

# The log files (MOSAIC_LOG_PATH) and the storage volume (MOSAIC_STORAGE_PATH) are the only places the server writes,
# so the container drops to the image's non-root user once both belong to it. A volume mounted at /data/storage takes
# the directory's ownership the first time it is created.
ENV MOSAIC_LOG_PATH=/app/logs \
    MOSAIC_STORAGE_PATH=/data/storage
RUN mkdir -p /app/logs /data/storage && chown -R $APP_UID:$APP_UID /app/logs /data/storage
USER $APP_UID

# Two ports, two audiences. 8080 is the API, the one a reverse proxy forwards to. 9464 is the private metrics port
# (MOSAIC_METRICS_PORT): /metrics and /internal/health are answered only when the connection arrived on it, decided by
# the socket's local port rather than the Host header, which any caller can set. Prometheus reaches it over the
# private network it shares with the container; it is never published. Moving MOSAIC_METRICS_PORT means moving it
# here too, or Kestrel never listens where the endpoints wait.
ENV ASPNETCORE_HTTP_PORTS=8080;9464
EXPOSE 8080 9464

HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD curl --fail --silent --output /dev/null http://localhost:8080/healthcheck || exit 1

ENTRYPOINT ["/usr/local/bin/entrypoint.sh"]
CMD ["dotnet", "ArturRios.Mosaic.WebApi.dll"]
