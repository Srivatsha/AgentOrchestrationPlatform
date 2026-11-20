// File: RequestAuditPipelineTests.cs
// Tests of the audited-endpoint pipeline itself (build-platform-audit; threat note T1, T2) on a small real ASP.NET host (TestServer) wired exactly like the
// Platform API (AddPlatformAuditing, AddAuditAspNetCore, AddAuditDeferredQueue, AddRequestAudit, UseRequestAudit) and writing to the real audit store
// on the test database. The small host runs in the Production environment (the default of WebApplication.CreateBuilder), so a malformed body is NOT
// thrown as an exception (PA-F06's Production path). Coalescing runs on a manual clock with a one-hour window and an explicit flush (QA-09).
// Proven here:
//   - an [Audited] endpoint whose metadata was added WITHOUT the capture filter writes platform.request.unaudited (the forgotten audit is visible);
//   - a declared endpoint writes its event with the route id as an attribute; an unhandled exception writes it as Error (UNHANDLED_EXCEPTION);
//   - an endpoint that appends its own declared type through IAuditWriter gets exactly ONE row (QA-07: the middleware adds nothing);
//   - a Required endpoint that succeeds without RequireAuditAsync writes its row with REQUIRED_NOT_PREWRITTEN and logs an Error (PA-F03);
//   - a malformed JSON body to an audited endpoint (never reached) writes the declared event as Denied VALIDATION_FAILED, no unaudited row (PA-F06);
//   - injected services and special parameters are never harvested; route and body values are (PA-F07);
//   - repeated 401s of one key are coalesced: one immediate row, then one summary row with suppressedCount;
//   - beyond the global per-window cap, distinct keys only count, and one GlobalCapExceeded summary row carries the count.

using System.Net;
using System.Text;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
            AuditEventTypeDefinition.Of(ProbeType, "probe", AuditAttributeSpec.Identifier("thingId", loggable: true), AuditAttributeSpec.Identifier("secretId", loggable: true), AuditAttributeSpec.Integer("count", loggable: true)),
        };
    }

    /// <summary>A body with an id and a count (harvestable).</summary>
    /// <param name="ThingId">An id.</param>
    /// <param name="Count">A number.</param>
    public sealed record ProbeBody(Guid ThingId, int Count);

    /// <summary>A DI service whose public getters must never be read by the audit (PA-F07).</summary>
    public sealed class ProbeService
    {
        /// <summary>Gets an id that must never reach a row.</summary>
        public Guid SecretId { get; } = Guid.NewGuid();
    }

    /// <summary>Builds and starts the small host.</summary>
    /// <param name="cap">The global per-window cap of immediate coalesced rows.</param>
    /// <param name="clock">The manual coalescing clock.</param>
    /// <param name="logs">Collects the host's log entries.</param>
    /// <returns>The started app.</returns>
    private static async Task<WebApplication> StartAsync(int cap, ManualAuditClock clock, CapturingLoggerProvider? logs = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AuditTest"] = TestSupport.ConnectionString,
        });
        builder.Services.AddPlatformAuditing(builder.Configuration, "AuditTest", "audit-pipeline-test");
        builder.Services.AddAuditAspNetCore();
        builder.Services.AddAuditDeferredQueue();
        builder.Services.AddRequestAudit();
        builder.Services.AddSingleton<IAuditEventTypeProvider, ProbeTypes>();
        builder.Services.AddSingleton<ProbeService>();
        AuditTestHost.Use(builder.Services, clock, o => o.CoalesceMaxImmediatePerWindow = cap);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.Services.AddRouting();
        var app = builder.Build();
        app.UseRequestAudit();
        app.MapPost("/fallback", () => Results.Ok()).WithMetadata(new AuditedAttribute(ProbeType));
        app.MapPost("/things/{thingId:guid}", (Guid thingId) => Results.NoContent()).Audited(ProbeType);
        app.MapPost("/boom", IResult () => throw new InvalidOperationException("boom")).Audited(ProbeType);
        app.MapPost("/self", async (IAuditWriter writer) =>
        {
            await writer.AppendAsync(new AuditEvent { Category = "probe", EventType = ProbeType, Outcome = AuditOutcome.Granted });
            return Results.NoContent();
        }).Audited(ProbeType);
        app.MapPost("/required", () => Results.NoContent()).Audited(ProbeType, required: true);
        app.MapPost("/body", (ProbeBody body, ProbeService service) => Results.NoContent()).Audited(ProbeType);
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
        var clock = new ManualAuditClock();
        await using var app = await StartAsync(cap: 100, clock);
        var marker = Marker();
        using var client = Client(app, marker);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/fallback", null)).StatusCode);

        await AuditQueueProbe.WaitIdleAsync(app.Services);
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
        var clock = new ManualAuditClock();
        await using var app = await StartAsync(cap: 100, clock);
        var marker = Marker();
        using var client = Client(app, marker);
        var thing = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/things/{thing}", null)).StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => client.PostAsync("/boom", null));

        await AuditQueueProbe.WaitIdleAsync(app.Services);
        var rows = await AuditRows.WaitAsync(marker, r => r.Count >= 2);
        Assert.Equal(2, rows.Count);
        Assert.Equal((ProbeType, "Granted"), (rows[0].EventType, rows[0].Outcome));
        Assert.Contains(thing.ToString(), rows[0].Attributes, StringComparison.Ordinal);
        Assert.Equal((ProbeType, "Error", AuditReasonCodes.UnhandledException), (rows[1].EventType, rows[1].Outcome, rows[1].ReasonCode));
        await app.StopAsync();
    }

    /// <summary>QA-07: an endpoint that appends its own declared type through IAuditWriter gets exactly one row (the middleware adds nothing).</summary>
    [Fact]
    public async Task EndpointThatAppendsItsOwnType_GetsExactlyOneRow()
    {
        var clock = new ManualAuditClock();
        await using var app = await StartAsync(cap: 100, clock);
        var marker = Marker();
        using var client = Client(app, marker);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/self", null)).StatusCode);

        await AuditQueueProbe.WaitIdleAsync(app.Services);
        await Task.Delay(300);
        var row = Assert.Single(await AuditRows.ByUserAgentAsync(marker));
        Assert.Equal((ProbeType, "Granted"), (row.EventType, row.Outcome));
        await app.StopAsync();
    }

    /// <summary>PA-F03: a Required endpoint that succeeds without its pre-effect write is recorded with REQUIRED_NOT_PREWRITTEN and logged as an Error.</summary>
    [Fact]
    public async Task RequiredEndpoint_WithoutItsPreWrite_IsRecordedAsRequiredNotPrewritten()
    {
        var clock = new ManualAuditClock();
        var logs = new CapturingLoggerProvider();
        await using var app = await StartAsync(cap: 100, clock, logs);
        var marker = Marker();
        using var client = Client(app, marker);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/required", null)).StatusCode);

        await AuditQueueProbe.WaitIdleAsync(app.Services);
        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Count > 0));
        Assert.Equal((ProbeType, "Granted", AuditReasonCodes.RequiredNotPrewritten), (row.EventType, row.Outcome, row.ReasonCode));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error && e.Category.Contains("RequestAuditMiddleware", StringComparison.Ordinal) && e.Message.Contains(AuditReasonCodes.RequiredNotPrewritten, StringComparison.Ordinal));
        await app.StopAsync();
    }

    /// <summary>PA-F06 (Production path) and PA-F07: a malformed body is a Denied declared row (no fallback, no Error); a good body's ids are harvested,
    /// an injected service's getters never are.</summary>
    [Fact]
    public async Task MalformedBody_IsDeniedDeclared_AndInjectedServicesAreNeverHarvested()
    {
        var clock = new ManualAuditClock();
        var logs = new CapturingLoggerProvider();
        await using var app = await StartAsync(cap: 100, clock, logs);
        var marker = Marker();
        using var client = Client(app, marker);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/body", new StringContent("{ \"thingId\": ", Encoding.UTF8, "application/json"))).StatusCode);
        var thing = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/body", new StringContent($"{{\"thingId\":\"{thing}\",\"count\":7}}", Encoding.UTF8, "application/json"))).StatusCode);

        await AuditQueueProbe.WaitIdleAsync(app.Services);
        var rows = await AuditRows.WaitAsync(marker, r => r.Count >= 2);
        Assert.Equal(2, rows.Count);
        Assert.Equal((ProbeType, "Denied", "VALIDATION_FAILED"), (rows[0].EventType, rows[0].Outcome, rows[0].ReasonCode));
        Assert.Equal((ProbeType, "Granted"), (rows[1].EventType, rows[1].Outcome));
        Assert.Contains(thing.ToString(), rows[1].Attributes, StringComparison.Ordinal);
        Assert.Contains("\"count\":7", rows[1].Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(app.Services.GetRequiredService<ProbeService>().SecretId.ToString(), string.Join("|", rows.Select(r => r.AllText)), StringComparison.Ordinal);
        Assert.DoesNotContain("secretId", rows[1].Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Error && e.Category.Contains("RequestAuditMiddleware", StringComparison.Ordinal));
        await app.StopAsync();
    }

    /// <summary>T2: repeated 401s of one key write one immediate row and, once the window is closed and flushed, one summary row with the suppressed count.</summary>
    [Fact]
    public async Task Repeated401s_AreCoalesced()
    {
        var clock = new ManualAuditClock();
        await using var app = await StartAsync(cap: 100, clock);
        var marker = Marker();
        using var client = Client(app, marker);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/deny0")).StatusCode);
        }

        await AuditQueueProbe.CloseWindowsAsync(app.Services, clock);
        var rows = await AuditRows.WaitAsync(marker, r => r.Count >= 2);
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
        var clock = new ManualAuditClock();
        await using var app = await StartAsync(cap: 3, clock);
        var marker = Marker();
        using var client = Client(app, marker);
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/deny{i}")).StatusCode);
        }

        await AuditQueueProbe.CloseWindowsAsync(app.Services, clock);
        var rows = await AuditRows.WaitAsync(marker, r => r.Any(x => x.ReasonCode == AuditCoalescingWriter.CappedReasonCode));
        Assert.Equal(3, rows.Count(r => r.ReasonCode != AuditCoalescingWriter.CappedReasonCode));
        var summary = Assert.Single(rows, r => r.ReasonCode == AuditCoalescingWriter.CappedReasonCode);
        Assert.Contains("\"suppressedCount\":5", summary.Attributes, StringComparison.Ordinal);
        await app.StopAsync();
    }
}
