// File: OutboundTraceContextTests.cs
// build-opentelemetry, correlation proof for the Runner's two real outbound HTTP clients. The Worker's own DI registration
// (the Program.cs sequence: AddPlatformTelemetry, AddAgentRunnerInfrastructureCore, AddAgentRunnerWorkerHost) is composed, and the REAL
// Credential Broker client (ICredentialBrokerClient, HttpCredentialBrokerClient) and the REAL Platform API internal client
// (IApprovalTaskService, HttpApprovalTaskServiceClient, which calls /internal/v1/approval-tasks and signs with the service-token handler)
// are resolved from it and pointed, by configuration only, at one stub Kestrel server on a free port that records the request headers.
// Each client is called inside an active platform span that carries baggage and a tracestate. Asserted: the stub received a W3C
// traceparent whose trace id is the active span's, and received NO baggage and NO tracestate header (security control T1/T4: only
// traceparent ever leaves the process).

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using System.Collections.Concurrent;
using System.Diagnostics;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.OpenTelemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using OtelTracerProvider = OpenTelemetry.Trace.TracerProvider;

/// <summary>The Worker's real outbound clients send traceparent only, carrying the active trace.</summary>
public sealed class OutboundTraceContextTests : IAsyncLifetime
{
    private readonly ConcurrentQueue<(string Path, Dictionary<string, string> Headers)> _received = new();
    private WebApplication _stub = null!;
    private string _stubAddress = null!;

    /// <summary>Starts the recording stub server on a free port.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Listen on a free loopback port with no telemetry of its own.
    /// 2. Record every request's path and headers; answer the credential route 403 (a denial the client maps to an exception) and the
    ///    approval-task route 200 with a task id.
    /// </remarks>
    public async Task InitializeAsync()
    {
        var port = TestPorts.GetFree();
        _stubAddress = $"http://127.0.0.1:{port}";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(_stubAddress);
        builder.Logging.ClearProviders();
        _stub = builder.Build();
        _stub.Run(async context =>
        {
            _received.Enqueue((context.Request.Path.Value ?? string.Empty, context.Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString())));
            if (context.Request.Path.StartsWithSegments("/credentials"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { detail = "stub denial" });
                return;
            }

            await context.Response.WriteAsJsonAsync(new { approvalTaskId = Guid.NewGuid() });
        });
        await _stub.StartAsync();
    }

    /// <summary>Stops the stub server.</summary>
    /// <returns>A task that completes when the stub has stopped.</returns>
    public async Task DisposeAsync() => await _stub.DisposeAsync();

    /// <summary>Both real clients send the active trace id as traceparent and never baggage or tracestate.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Compose the Worker's DI registration against the stub address, build the host, and force the tracer provider to exist.
    /// 2. Start a platform span, give it baggage and a tracestate, and scope the call to a tenant (the service-token handler needs it).
    /// 3. Call the real credential client (expecting its denial exception) and the real internal client (expecting a task id).
    /// 4. Assert, for each stub request, a traceparent with the span's trace id, and no baggage or tracestate header.
    /// </remarks>
    [Fact]
    public async Task RealCredentialBrokerAndPlatformApiClients_SendTraceparentOnly_WithTheActiveTraceId()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"outbound-{Guid.NewGuid():N}", _stubAddress, _stubAddress));
        builder.Configuration["Observability:Exporter"] = "Null";
        builder.Services.AddPlatformTelemetry(builder.Configuration);
        builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration);
        builder.Services.AddAgentRunnerWorkerHost();
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<OtelTracerProvider>();

        using var scope = host.Services.CreateScope();
        var broker = scope.ServiceProvider.GetRequiredService<ICredentialBrokerClient>();
        var approvals = scope.ServiceProvider.GetRequiredService<AgentPlatform.ApprovalsHitl.Application.Interfaces.IApprovalTaskService>();

        using var span = PlatformTelemetry.Source.StartActivity("test.outbound", ActivityKind.Internal);
        Assert.NotNull(span);
        span.AddBaggage("secret.tenant", "must-not-leave");
        span.TraceStateString = "vendor=must-not-leave";

        // The Broker client authenticates (build-connector-credentials): the call needs the run's tenant in the ServiceCallScope to mint its token.
        using (ServiceCallScope.ForTenant(Guid.NewGuid()))
        {
            await Assert.ThrowsAsync<CredentialCheckoutDeniedException>(() => broker.RequestAsync(
                new CredentialLeaseRequest(new AgentPlatform.AgentRuntime.Domain.ValueObjects.RunId(Guid.NewGuid()), new AgentPlatform.AgentRuntime.Domain.ValueObjects.CredentialScope("server-tcp", "connect"), null),
                CancellationToken.None));
        }

        using (ServiceCallScope.ForTenant(Guid.NewGuid()))
        {
            var taskId = await approvals.CreateAsync(new CreateApprovalTaskRequest(
                new AgentPlatform.ApprovalsHitl.Domain.ValueObjects.RunId(Guid.NewGuid()), "node", "role:Approver", TimeSpan.FromMinutes(5)));
            Assert.NotEqual(Guid.Empty, taskId.Value);
        }

        var requests = _received.ToList();
        Assert.Contains(requests, r => r.Path.StartsWith("/credentials", StringComparison.Ordinal));
        Assert.Contains(requests, r => r.Path.StartsWith("/internal/v1/approval-tasks", StringComparison.Ordinal));
        Assert.All(requests, r =>
        {
            Assert.True(r.Headers.TryGetValue("traceparent", out var traceparent), $"no traceparent on {r.Path}");
            Assert.Equal(span.TraceId.ToString(), traceparent!.Split('-')[1]);
            Assert.False(r.Headers.ContainsKey("baggage"), $"baggage sent on {r.Path}");
            Assert.False(r.Headers.ContainsKey("tracestate"), $"tracestate sent on {r.Path}");
        });
    }
}
