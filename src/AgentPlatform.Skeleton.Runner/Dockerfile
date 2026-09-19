# Dockerfile: build-devops-infrastructure's container image definition for the
# Runner deployable (currently the Tier 0 walking-skeleton's Worker host; this
# is the pattern for every later .Worker host - e.g. the real Agent
# Runner/Executor - to copy). Lives beside the .csproj it packages for the
# same reason AgentPlatform.Skeleton.WebApi's Dockerfile does: it's a
# component-owned artifact, discovered by CI convention rather than by name.

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY AgentOrchestrationPlatform.sln ./
COPY src/AgentPlatform.Skeleton.Domain/ src/AgentPlatform.Skeleton.Domain/
COPY src/AgentPlatform.Skeleton.Application/ src/AgentPlatform.Skeleton.Application/
COPY src/AgentPlatform.Skeleton.Infrastructure/ src/AgentPlatform.Skeleton.Infrastructure/
COPY src/AgentPlatform.Skeleton.Runner/ src/AgentPlatform.Skeleton.Runner/

RUN dotnet restore "src/AgentPlatform.Skeleton.Runner/AgentPlatform.Skeleton.Runner.csproj"
RUN dotnet publish "src/AgentPlatform.Skeleton.Runner/AgentPlatform.Skeleton.Runner.csproj" \
    -c Release -o /app/publish --no-restore

# Plain runtime (no ASP.NET) image, Debian-based for the same ICU/globalization
# reason as the WebApi Dockerfile - this host opens a real SQL Server
# connection via the DTF SQL provider and needs real culture data.
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

# Run as the base image's built-in non-root user - see the identical note in
# AgentPlatform.Skeleton.WebApi's Dockerfile (security-agent review finding;
# chown first so the NLog File target can still write logs/ under /app).
RUN chown -R $APP_UID /app
USER $APP_UID

ENTRYPOINT ["dotnet", "AgentPlatform.Skeleton.Runner.dll"]
