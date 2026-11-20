# Dockerfile: container image for AgentPlatform.AgentRunner.Worker (execution zone: the Durable Task worker (no inbound port)).
# One of the three deployables of build-platform-api-consolidation (Platform API, Agent Runner
# Worker, Credential Broker); the pattern follows src/Skeleton/AgentPlatform.Skeleton.WebApi/Dockerfile.
# CI discovers it by convention. No key, connection string or secret is baked into the image:
# every one arrives as an environment variable or a mounted secret file at run time
# (see docs/network-isolation-design.md and infra/k8s/base).
#
# Browser engine (build-browser-engine, BE-C39, BE-C45, BE-C46): the image carries the version-locked Chromium and its OS libraries, installed AT BUILD TIME by
# scripts/install-browsers.sh from the driver that ships inside the exact Microsoft.Playwright package (1.65.1), so the browser revision cannot drift from the
# library. Nothing is downloaded when the container runs. The process runs as the non-root app user and Chromium's own sandbox stays ON (no --no-sandbox anywhere):
# that needs unprivileged user namespaces, so the pod runs with the seccomp profile infra/k8s/seccomp/agent-runner-browser.json (docker run:
# --security-opt seccomp=infra/k8s/seccomp/agent-runner-browser.json --cap-add SYS_CHROOT). BrowserEngine:Enabled is NOT set here or in the k8s base; the browser-engine component turns it on (default off).
# Both base images are pinned by digest (BE-C46). To refresh a digest:
#   docker buildx imagetools inspect mcr.microsoft.com/dotnet/aspnet:8.0   (take the top-level Digest), then change the ARG below and review the diff.
# Build context is the repository root:
#   docker build -f src/AgentRunner/AgentPlatform.AgentRunner.Worker/Dockerfile .

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:8.0@sha256:1b955f179b02df4f0eb5fadedaa898cbe44d620a64aab52eec72c8e91d1355b5
ARG ASPNET_IMAGE=mcr.microsoft.com/dotnet/aspnet:8.0@sha256:dccacae9e0e103b5d3ba5fbe442dd8d3316b990cd8f2ec9be0a0ec9db0c0e520

FROM ${SDK_IMAGE} AS build
WORKDIR /src

# The host references several component projects, so the whole src tree is copied before restore.
COPY AgentOrchestrationPlatform.sln ./
COPY src/ src/
# AgentPlatform.AgentToolkit.Application embeds docs/connectors/connector-manifest.schema.json (..\..\..\docs\connectors from its project folder).
COPY docs/connectors/ docs/connectors/

RUN dotnet restore "src/AgentRunner/AgentPlatform.AgentRunner.Worker/AgentPlatform.AgentRunner.Worker.csproj"
RUN dotnet publish "src/AgentRunner/AgentPlatform.AgentRunner.Worker/AgentPlatform.AgentRunner.Worker.csproj" -c Release -o /app/publish --no-restore

# Debian-based runtime image on purpose: InvariantGlobalization is off, so ICU data must exist.
FROM ${ASPNET_IMAGE} AS final
WORKDIR /app

COPY --from=build /app/publish .

# Chromium and its OS libraries (apt, so this step runs as root), from the published .playwright driver of the pinned package. The browsers live in a
# root-owned, world-readable folder; the engine reads it through BrowserEngine:BrowsersPath. The Runner's work folder (a fresh profile folder per session)
# is a separate writable folder, which the deployment mounts as an emptyDir.
COPY scripts/install-browsers.sh /tmp/install-browsers.sh
#   libatomic1 first: the driver's bundled node needs it and the slim aspnet image lacks it.
RUN apt-get update && apt-get install -y --no-install-recommends libatomic1 \
    && bash /tmp/install-browsers.sh --driver /app/.playwright --path /opt/ms-playwright --with-deps \
    && rm -rf /var/lib/apt/lists/* /tmp/install-browsers.sh \
    && chmod -R a+rX /opt/ms-playwright \
    && mkdir -p /var/browser-work \
    && chown $APP_UID /var/browser-work

# Run-time settings that are facts of the image (where the browsers are, where session folders go). PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD makes any accidental
# download attempt a no-op. BrowserEngine__Enabled is deliberately absent.
ENV PLAYWRIGHT_BROWSERS_PATH=/opt/ms-playwright \
    PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1 \
    BrowserEngine__BrowsersPath=/opt/ms-playwright \
    BrowserEngine__WorkRoot=/var/browser-work

# Non-root; chown first because NLog writes a logs/ directory under /app.
RUN chown -R $APP_UID /app
USER $APP_UID

ENTRYPOINT ["dotnet", "AgentPlatform.AgentRunner.Worker.dll"]
