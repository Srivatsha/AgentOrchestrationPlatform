# Dockerfile: container image for AgentPlatform.PlatformApi (web zone: Gateway, Registry and Approvals in one host with the background services).
# One of the three deployables of build-platform-api-consolidation (Platform API, Agent Runner
# Worker, Credential Broker); the pattern follows src/Skeleton/AgentPlatform.Skeleton.WebApi/Dockerfile.
# CI discovers it by convention. No key, connection string or secret is baked into the image:
# every one arrives as an environment variable or a mounted secret file at run time
# (see docs/network-isolation-design.md and infra/k8s/base).
# Build context is the repository root:
#   docker build -f src/PlatformApi/AgentPlatform.PlatformApi/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# The host references several component projects, so the whole src tree is copied before restore.
COPY AgentOrchestrationPlatform.sln ./
COPY src/ src/
# AgentPlatform.AgentToolkit.Application (reached through the Gateway projects) embeds docs/connectors/connector-manifest.schema.json.
COPY docs/connectors/ docs/connectors/

RUN dotnet restore "src/PlatformApi/AgentPlatform.PlatformApi/AgentPlatform.PlatformApi.csproj"
RUN dotnet publish "src/PlatformApi/AgentPlatform.PlatformApi/AgentPlatform.PlatformApi.csproj" -c Release -o /app/publish --no-restore

# Debian-based runtime image on purpose: InvariantGlobalization is off, so ICU data must exist.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
EXPOSE 5000
ENV ASPNETCORE_URLS=http://+:5000
COPY --from=build /app/publish .

# Non-root; chown first because NLog writes a logs/ directory under /app.
RUN chown -R $APP_UID /app
USER $APP_UID

ENTRYPOINT ["dotnet", "AgentPlatform.PlatformApi.dll"]
