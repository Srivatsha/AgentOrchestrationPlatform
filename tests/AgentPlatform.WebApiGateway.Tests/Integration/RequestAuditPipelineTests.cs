// File: RequestAuditPipelineTests.cs
// Tests of the audited-endpoint pipeline itself (build-platform-audit; threat note T1, T2) on a small real ASP.NET host (TestServer) wired exactly like the
// Platform API (AddPlatformAuditing, AddAuditAspNetCore, AddAuditDeferredQueue, AddRequestAudit, UseRequestAudit) and writing to the real audit store
// on the test database. Proven here:
//   - an [Audited] endpoint whose metadata was added WITHOUT the capture filter writes platform.request.unaudited (the forgotten audit is visible);
//   - a declared endpoint writes its event with the route id as an attribute; an unhandled exception writes it as Error (UNHANDLED_EXCEPTION);
//   - repeated 401s of one key are coalesced: one immediate row, then one summary row with suppressedCount;
//   - beyond the global per-window cap, distinct keys only count, and one GlobalCapExceeded summary row carries the count.

using System.Net;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The request audit pipeline on a small real host; see this file's header.</summary>
public sealed class RequestAuditPipelineTests
{
    private const string ProbeType = "probe.action.done";

    private sealed class ProbeTypes : IAuditEventTypeProvider
    {
        public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
        {
            AuditEventTypeDefinition.Of(ProbeType, "probe", AuditAttributeSpec.Identifier("thingId", loggable: true)),
        };
    }

    /// <summary>Builds and starts the small host.</summary>
    /// <param name="cap">The global per-window cap of immediate coalesced rows.</param>
    /// <returns>The started app.</returns>
    private static async Task<WebApplication> StartAsync(int cap)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AuditTest"] = TestSupport.ConnectionString,
            ["Audit:CoalesceWindowSeconds"] = "2",
            ["Audit:CoalesceMaxImmediatePerWindow"] = cap.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        builder.Services.AddPlatformAuditing(builder.Configuration, "AuditTest", "audit-pipeline-test");
        builder.Services.AddAuditAspNetCore();
        builder.Services.AddAuditDeferredQueue();
        builder.Services.AddRequestAudit();
        builder.Services.AddSingleton<IAuditEventTypeProvider, ProbeTypes>();
        builder.Services.AddRouting();
        var app = builder.Build();
        app.UseRequestAudit();
        app.MapPost("/fallback", () => Results.Ok()).WithMetadata(new AuditedAttribute(ProbeType));
        app.MapPost("/things/{thingId:guid}", (Guid thingId) => Results.NoContent()).Audited(ProbeType);
        app.MapPost("/boom", IResult () => throw new InvalidOperationException("boom")).Audited(ProbeType);
        for (var i = 0; i < 8; i++)
        {
            app.MapGet($"/deny{i}", () => Results.StatusCode(StatusCodes.Status401Unauthorized));
        }

        await app.StartAsync();
        return app;
    }

    private static HttpClient Client(WebApplication app, string marker)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    private static string Marker() => "pipeline/" + Guid.NewGuid().ToString("N");

    /// <summary>T1: an [Audited] endpoint completing without its capture filter writes platform.request.unaudited with the route and declared type.</summary>
    [Fact]
    public async Task AuditedEndpoint_WithoutItsPipeline_WritesTheFallbackRow()
    {
        await using var app = await StartAsync(cap: 100);
        var marker = Marker();
        using var client = Client(app, marker);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/fallback", null)).StatusCode);

        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Count > 0));
        Assert.Equal(RequestAuditEventTypes.RequestUnaudited, row.EventType);
        Assert.Equal("Granted", row.Outcome);
        Assert.Contains("\"declaredType\":\"probe.action.done\"", row.Attributes, StringComparison.Ordinal);
        Assert.Contains("\"route\":\"/fallback\"", row.Attributes, StringComparison.Ordinal);
        await app.StopAsync();
    }

    /// <summary>A declared endpoint writes its event with the route id; an unhandled exception writes it as Error with UNHANDLED_EXCEPTION.</summary>
    [Fact]
    public async Task DeclaredEndpoint_WritesItsEvent_AndAnExceptionIsAnErrorRow()
    {
        await using var app = await StartAsync(cap: 100);
        var marker = Marker();
        using var client = Client(app, marker);
        var thing = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/things/{thing}", null)).StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => client.PostAsync("/boom", null));

        var rows = await AuditRows.WaitAsync(marker, r => r.Count >= 2);
        Assert.Equal(2, rows.Count);
        Assert.Equal((ProbeType, "Granted"), (rows[0].EventType, rows[0].Outcome));
        Assert.Contains(thing.ToString(), rows[0].Attributes, StringComparison.Ordinal);
        Assert.Equal((ProbeType, "Error", AuditReasonCodes.UnhandledException), (rows[1].EventType, rows[1].Outcome, rows[1].ReasonCode));
        await app.StopAsync();
    }

    /// <summary>T2: repeated 401s of one key write one immediate row and, after the window, one summary row with the suppressed count.</summary>
    [Fact]
    public async Task Repeated401s_AreCoalesced()
    {
        await using var app = await StartAsync(cap: 100);
        var marker = Marker();
        using var client = Client(app, marker);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/deny0")).StatusCode);
        }

        var rows = await AuditRows.WaitAsync(marker, r => r.Count >= 2, seconds: 20);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(RequestAuditEventTypes.AuthenticationFailed, r.EventType));
        Assert.DoesNotContain("suppressedCount", rows[0].Attributes, StringComparison.Ordinal);
        Assert.Contains("\"suppressedCount\":4", rows[1].Attributes, StringComparison.Ordinal);
        await app.StopAsync();
    }

    /// <summary>T2: beyond the global cap of immediate rows per window, distinct keys only count; one GlobalCapExceeded summary carries the count.</summary>
    [Fact]
    public async Task DistinctKeys_BeyondTheGlobalCap_AreSummarised()
    {
        await using var app = await StartAsync(cap: 3);
        var marker = Marker();
        using var client = Client(app, marker);
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/deny{i}")).StatusCode);
        }

        var rows = await AuditRows.WaitAsync(marker, r => r.Any(x => x.ReasonCode == AuditCoalescingWriter.CappedReasonCode), seconds: 20);
        Assert.Equal(3, rows.Count(r => r.ReasonCode != AuditCoalescingWriter.CappedReasonCode));
        var summary = Assert.Single(rows, r => r.ReasonCode == AuditCoalescingWriter.CappedReasonCode);
        Assert.Contains("\"suppressedCount\":5", summary.Attributes, StringComparison.Ordinal);
        await app.StopAsync();
    }
}
