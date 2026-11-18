# Dockerfile: build-devops-infrastructure's container image definition for the
# WebApi deployable (currently the Tier 0 walking-skeleton's Api host; the same
# multi-stage shape is the pattern every later .Api/.Worker host in this
# solution should copy, per this chunk's Deliverables). It lives inside the
# project directory it packages (not under infra/) because a Dockerfile is a
# component-owned build artifact, the same way its .csproj is - CI discovers
# it by convention (see .github/workflows/ci.yml's discover-images job) rather
# than this file being registered anywhere by name.
#
# Two-stage build: an SDK image compiles and publishes, the much smaller ASP.NET
# runtime image only carries the published output - keeps the shipped image
# free of the SDK/compiler toolchain.

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy the whole solution before restoring: this project references
# AgentPlatform.Skeleton.Application/Infrastructure/Domain via ProjectReference,
# so a narrower COPY (just this project's folder) would fail restore.
COPY AgentOrchestrationPlatform.sln ./
COPY src/Skeleton/AgentPlatform.Skeleton.Domain/ src/Skeleton/AgentPlatform.Skeleton.Domain/
COPY src/Skeleton/AgentPlatform.Skeleton.Application/ src/Skeleton/AgentPlatform.Skeleton.Application/
COPY src/Skeleton/AgentPlatform.Skeleton.Infrastructure/ src/Skeleton/AgentPlatform.Skeleton.Infrastructure/
COPY src/Skeleton/AgentPlatform.Skeleton.WebApi/ src/Skeleton/AgentPlatform.Skeleton.WebApi/

RUN dotnet restore "src/Skeleton/AgentPlatform.Skeleton.WebApi/AgentPlatform.Skeleton.WebApi.csproj"
RUN dotnet publish "src/Skeleton/AgentPlatform.Skeleton.WebApi/AgentPlatform.Skeleton.WebApi.csproj" \
    -c Release -o /app/publish --no-restore

# Deliberately the non-Alpine aspnet runtime image: Alpine's musl-based ICU
# packaging is exactly the kind of globalization gap Tier 0's findings note
# (build-walking-skeleton/SKILL.md item 3) flagged for Microsoft.Data.SqlClient
# - InvariantGlobalization is off in this project's .csproj on purpose, so the
# base image must actually ship ICU data, which the Debian-based image does.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish .

# Run as the base image's built-in non-root user rather than the container
# default (root) - flagged by security-agent review as a hardening gap with
# no functional cost to fix. chown runs before the USER switch because NLog's
# File target (see nlog.config) needs write access under /app at runtime to
# create its logs/ directory, which the plain COPY above leaves root-owned.
RUN chown -R $APP_UID /app
USER $APP_UID

ENTRYPOINT ["dotnet", "AgentPlatform.Skeleton.WebApi.dll"]
