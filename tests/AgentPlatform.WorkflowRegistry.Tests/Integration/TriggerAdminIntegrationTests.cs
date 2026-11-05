// File: TriggerAdminIntegrationTests.cs
// Real-database proof of the trigger management service Studio uses, and of the full scheduled
// path behind it: a Cron trigger created through ITriggerAdminService is picked up by the REAL
// scheduler (real repository, real fire ledger, real CronTrigger) and starts a run through the REAL
// HttpWorkflowRunTrigger - only the final HTTP hop to the Gateway is a recording stub, so the test
// can assert exactly what would have been sent (bearer token tenant, workflow id) without a
// Gateway process. A webhook trigger's secret is generated server-side, shown once, stored only as
// a hash, and authenticates through the real WebhookTrigger.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;
using AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;
using Xunit;
using TriggerId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.TriggerId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests for <see cref="EfTriggerAdminService"/> and the scheduled-run path.</summary>
public sealed class TriggerAdminIntegrationTests : IAsyncLifetime
{
    private const string SigningKey = "PNPKtIDIVW23TIK+jLljecZBt5OAZ5I6OrY/OYwk9Ro=";

    private Guid _workflowId;

    /// <summary>Inserts a fresh workflow owned by the dev tenant.</summary>
    public async Task InitializeAsync()
    {
        _workflowId = Guid.NewGuid();
        await using var db = TestSupport.BuildContext();
        db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(TestSupport.DevTenantId),
            Name = $"IT-TriggerAdmin-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Removes every row this test created, children first.</summary>
    public async Task DisposeAsync()
    {
        await using var db = TestSupport.BuildContext();
        var triggerIds = await db.Triggers.Where(t => t.WorkflowId == _workflowId).Select(t => t.TriggerId).ToListAsync();
        db.TriggerFireLog.RemoveRange(db.TriggerFireLog.Where(f => triggerIds.Contains(f.TriggerId)));
        db.Triggers.RemoveRange(db.Triggers.Where(t => t.WorkflowId == _workflowId));
        db.WorkflowDefinitions.RemoveRange(db.WorkflowDefinitions.Where(w => w.WorkflowId == _workflowId));
        await db.SaveChangesAsync();
    }

    /// <summary>Builds the service, with a fixed clock when a test needs one.</summary>
    private static EfTriggerAdminService Service(WorkflowRegistryDbContext db, TimeProvider? clock = null) => new(db, clock ?? TimeProvider.System);

    /// <summary>A valid cron expression is stored enabled with a next fire time; a bad one is rejected and nothing is stored.</summary>
    [Fact]
    public async Task CreateCron_ValidStored_InvalidRejected()
    {
        await using var db = TestSupport.BuildContext();
        var service = Service(db);

        var created = await service.CreateCronAsync(new WorkflowId(_workflowId), "*/5 * * * *");

        Assert.Equal("Cron", created.Trigger.TriggerType);
        Assert.True(created.Trigger.IsEnabled);
        Assert.Equal("*/5 * * * *", created.Trigger.CronExpression);
        Assert.NotNull(created.Trigger.NextFireUtc);
        Assert.Null(created.WebhookSecret);

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateCronAsync(new WorkflowId(_workflowId), "every day please"));
        Assert.Single(await service.ListAsync(new WorkflowId(_workflowId)));
    }

    /// <summary>The webhook secret is returned once, only its hash is persisted, the list never shows it, and the real WebhookTrigger authenticates with it.</summary>
    [Fact]
    public async Task CreateWebhook_SecretShownOnce_StoredOnlyAsHash_AuthenticatesRealWebhookTrigger()
    {
        await using var db = TestSupport.BuildContext();
        var service = Service(db);

        var created = await service.CreateWebhookAsync(new WorkflowId(_workflowId));

        Assert.False(string.IsNullOrWhiteSpace(created.WebhookSecret));
        await using var read = TestSupport.BuildContext();
        var stored = await read.Triggers.SingleAsync(t => t.TriggerId == created.Trigger.TriggerId);
        Assert.DoesNotContain(created.WebhookSecret!, stored.ConfigJson);
        Assert.Contains("sharedSecretHash", stored.ConfigJson, StringComparison.OrdinalIgnoreCase);

        var listed = await service.ListAsync(new WorkflowId(_workflowId));
        Assert.DoesNotContain(created.WebhookSecret!, JsonSerializer.Serialize(listed));

        var trigger = new WebhookTrigger();
        string Context(string? secret) => secret ?? string.Empty;
        TriggerContext Ctx(string? secret) => new()
        {
            TriggerId = new TriggerId(created.Trigger.TriggerId),
            WorkflowId = new WorkflowId(_workflowId),
            ConfigJson = stored.ConfigJson,
            EvaluationTimeUtc = DateTimeOffset.UtcNow,
            PollWindow = TimeSpan.FromSeconds(30),
            WebhookProvidedSecret = secret,
        };
        Assert.True((await trigger.EvaluateAsync(Ctx(created.WebhookSecret))).ShouldFire);
        Assert.True((await trigger.EvaluateAsync(Ctx("wrong-secret"))).Faulted);
    }

    /// <summary>Disabling and re-enabling is persisted; an unknown trigger id answers null rather than throwing.</summary>
    [Fact]
    public async Task SetEnabled_PersistsAndUnknownTriggerIsNull()
    {
        await using var db = TestSupport.BuildContext();
        var service = Service(db);
        var created = await service.CreateCronAsync(new WorkflowId(_workflowId), "0 * * * *");

        var off = await service.SetEnabledAsync(new WorkflowId(_workflowId), new TriggerId(created.Trigger.TriggerId), false);
        Assert.False(off!.IsEnabled);
        Assert.Null(off.NextFireUtc);

        await using var read = TestSupport.BuildContext();
        Assert.False((await read.Triggers.SingleAsync(t => t.TriggerId == created.Trigger.TriggerId)).IsEnabled);

        var on = await service.SetEnabledAsync(new WorkflowId(_workflowId), new TriggerId(created.Trigger.TriggerId), true);
        Assert.True(on!.IsEnabled);
        Assert.NotNull(on.NextFireUtc);

        Assert.Null(await service.SetEnabledAsync(new WorkflowId(_workflowId), TriggerId.New(), true));
    }

    /// <summary>A different tenant can neither list, create on, nor toggle triggers of this workflow: it reads as "no such workflow".</summary>
    [Fact]
    public async Task OtherTenant_CannotListCreateOrToggle()
    {
        await using var db = TestSupport.BuildContext();
        var created = await Service(db).CreateCronAsync(new WorkflowId(_workflowId), "0 * * * *");

        await using var otherDb = TestSupport.BuildContext(Guid.NewGuid());
        var other = Service(otherDb);

        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => other.ListAsync(new WorkflowId(_workflowId)));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => other.CreateWebhookAsync(new WorkflowId(_workflowId)));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => other.SetEnabledAsync(new WorkflowId(_workflowId), new TriggerId(created.Trigger.TriggerId), false));

        await using var read = TestSupport.BuildContext();
        Assert.True((await read.Triggers.SingleAsync(t => t.TriggerId == created.Trigger.TriggerId)).IsEnabled);
    }

    /// <summary>
    /// The whole scheduled path against the real database: a cron trigger created through the
    /// admin service fires on the scheduler's poll, starts a run via the real HttpWorkflowRunTrigger
    /// with a bearer token carrying the workflow's TENANT, fires only once for the same occurrence
    /// (restart-safe ledger), and a disabled trigger fires never.
    /// </summary>
    [Fact]
    public async Task ScheduledTrigger_FiresOnce_WithTenantToken_AndDisabledNeverFires()
    {
        await using var adminDb = TestSupport.BuildContext();
        var admin = Service(adminDb);
        var enabled = await admin.CreateCronAsync(new WorkflowId(_workflowId), "* * * * *");
        var disabledWorkflowTrigger = await admin.CreateCronAsync(new WorkflowId(_workflowId), "* * * * *");
        await admin.SetEnabledAsync(new WorkflowId(_workflowId), new TriggerId(disabledWorkflowTrigger.Trigger.TriggerId), false);

        var stub = new RecordingHandler();
        // Two scheduler "processes" sharing only the database: the second models a restart.
        var firstCycleTime = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(3).AddMinutes(7).AddSeconds(2), TimeSpan.Zero);
        await RunPollCycleAsync(stub, firstCycleTime);
        await RunPollCycleAsync(stub, firstCycleTime.AddSeconds(5));

        var mine = stub.Requests.Where(r => r.Body.Contains(_workflowId.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
        var request = Assert.Single(mine);
        Assert.Equal("Bearer", request.AuthScheme);
        Assert.Contains("Idempotency-Key", request.Headers);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(request.AuthParameter);
        Assert.Equal(TestSupport.DevTenantId.ToString(), jwt.Claims.Single(c => c.Type == "tenant_id").Value);
        Assert.Equal(enabled.Trigger.TriggerId.ToString(), jwt.Claims.Single(c => c.Type == "sub").Value);
        Assert.Equal("Operator", jwt.Claims.Single(c => c.Type == "role").Value);

        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(_workflowId.ToString(), body.RootElement.GetProperty("workflowId").GetString());

        await using var read = TestSupport.BuildContext();
        Assert.Equal(1, await read.TriggerFireLog.CountAsync(f => f.TriggerId == enabled.Trigger.TriggerId));
        Assert.Equal(0, await read.TriggerFireLog.CountAsync(f => f.TriggerId == disabledWorkflowTrigger.Trigger.TriggerId));
    }

    /// <summary>
    /// A retried occurrence reuses its Gateway idempotency key, and a different occurrence doesn't. A fresh
    /// key per attempt is what let a lost response start a second run.
    /// </summary>
    [Fact]
    public void IdempotencyKey_IsStablePerOccurrence_AndWithinTheGatewayLimit()
    {
        var trigger = new TriggerId(_workflowId);

        var key = HttpWorkflowRunTrigger.IdempotencyKeyFor(trigger, "delivery-1");

        Assert.Equal(key, HttpWorkflowRunTrigger.IdempotencyKeyFor(trigger, "delivery-1"));
        Assert.NotEqual(key, HttpWorkflowRunTrigger.IdempotencyKeyFor(trigger, "delivery-2"));
        Assert.True(HttpWorkflowRunTrigger.IdempotencyKeyFor(trigger, new string('x', 5000)).Length <= 200);
    }

    /// <summary>The real ledger: a released occurrence can be recorded again, and on the same context too.</summary>
    [Fact]
    public async Task FireLedger_ReleasedOccurrence_CanBeRecordedAgain()
    {
        await using var db = TestSupport.BuildContext();
        var service = Service(db);
        var created = await service.CreateCronAsync(new WorkflowId(_workflowId), "*/5 * * * *");
        var triggerId = new TriggerId(created.Trigger.TriggerId);
        var ledger = new IdempotentTriggerFireLedger(db, TimeProvider.System);

        Assert.True(await ledger.TryRecordFireAsync(triggerId, "occurrence"));
        Assert.False(await ledger.TryRecordFireAsync(triggerId, "occurrence"));

        await ledger.ReleaseFireAsync(triggerId, "occurrence");

        Assert.True(await ledger.TryRecordFireAsync(triggerId, "occurrence"));
    }

    /// <summary>Runs one real scheduler poll with the HTTP call to the Gateway captured.</summary>
    private static async Task RunPollCycleAsync(RecordingHandler handler, DateTimeOffset now)
    {
        await using var db = TestSupport.BuildContext();
        var clock = new FixedClock(now);
        var runTrigger = new HttpWorkflowRunTrigger(
            new HttpClient(handler),
            Options.Create(new WorkflowRunTriggerOptions { RunStartEndpoint = "http://gateway.test/api/v1/runs" }),
            new ServiceTokenIssuer(Options.Create(new ServiceTokenOptions { SigningKeyBase64 = SigningKey }), clock),
            new SqlWorkflowTenantLookup(TestSupport.ConnectionString),
            NullLogger<HttpWorkflowRunTrigger>.Instance);
        var scheduler = new TriggerSchedulerService(
            new AgentPlatform.WorkflowRegistry.Application.Interfaces.ITrigger[] { new CronTrigger(), new WebhookTrigger() },
            new EfTriggerDefinitionRepository(db),
            new IdempotentTriggerFireLedger(db, clock),
            runTrigger,
            clock,
            NullLogger<TriggerSchedulerService>.Instance,
            TimeSpan.FromSeconds(30));

        await scheduler.RunPollingCycleAsync();
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;
        /// <summary>Creates a clock stopped at the given instant.</summary>
        public FixedClock(DateTimeOffset now) => _now = now;
        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed record Captured(string Body, string? AuthScheme, string? AuthParameter, IReadOnlyCollection<string> Headers);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly List<Captured> _requests = new();
        public IReadOnlyList<Captured> Requests { get { lock (_requests) { return _requests.ToList(); } } }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_requests)
            {
                _requests.Add(new Captured(body, request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter, request.Headers.Select(h => h.Key).ToList()));
            }

            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }
}
