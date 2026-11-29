// File: PlatformHostAuditTests.cs
// Tests of the Platform API host's background-service audit (build-platform-audit; threat note section 6, T10) with the host's REAL registrations and the
// real audit store: the SLA escalation adapter writes approvals.task.escalated as the system principal (Granted with the recipient count, Denied with
// NO_ADMINISTRATOR), and the in-process trigger refuses an unknown trigger with a workflows.trigger.fired Denied row as the trigger-scheduler service.
// QA-06: an enabled trigger of a promoted workflow, with the seeded permission, starts a run (one Granted row with the run id); a disabled trigger is
// exactly TRIGGER_NOT_ENABLED; a host whose permission checker grants nothing gives exactly PermissionMissing.
// LEFT (queue step 16): this class counts whole-tenant rows or needs more personas than the fixed Settings and Isolation tenants hold users for, so it still
// builds a throwaway tenant through the Legacy helpers of TestSupport/PersonaTenant (see the queue step 16 report). It is the only reason those helpers exist.

using System.Net.Http.Json;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The host's background audit; see this file's header.</summary>
public sealed class PlatformHostAuditTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public PlatformHostAuditTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>The escalation adapter writes Granted and Denied rows with ids and counts only, as the system principal of the host.</summary>
    [Fact]
    public async Task EscalationAdapter_WritesSystemRows()
    {
        var tenant = await PersonaTenant.CreateLegacyAsync();
        var run = Guid.NewGuid();
        var escalated = Guid.NewGuid();
        var refused = Guid.NewGuid();
        var audit = _factory.Services.GetRequiredService<IApprovalEscalationAudit>();
        await audit.RecordEscalationAsync(tenant.TenantId, run, escalated, 2, null, CancellationToken.None);
        await audit.RecordEscalationAsync(tenant.TenantId, run, refused, 0, "NO_ADMINISTRATOR", CancellationToken.None);

        var rows = await AuditRows.QueryAsync("EventType = 'approvals.task.escalated' AND RunId = @r", ("@r", run));
        Assert.Equal(2, rows.Count);
        Assert.Equal(("Granted", (string?)null), (rows[0].Outcome, rows[0].ReasonCode));
        Assert.Contains("\"recipients\":2", rows[0].Attributes, StringComparison.Ordinal);
        Assert.Contains(escalated.ToString(), rows[0].Attributes, StringComparison.Ordinal);
        Assert.Equal(("Denied", (string?)"NO_ADMINISTRATOR"), (rows[1].Outcome, rows[1].ReasonCode));
        Assert.All(rows, r =>
        {
            Assert.Equal("Service", r.PrincipalType);
            Assert.Equal(tenant.TenantId, r.TenantId);
            Assert.Contains("system:", r.AllText, StringComparison.Ordinal);
        });
    }

    /// <summary>A trigger that is not an enabled trigger of its workflow is refused and audited as workflows.trigger.fired Denied by the trigger-scheduler service.</summary>
    [Fact]
    public async Task UnknownTrigger_IsRefused_AndAudited()
    {
        var tenant = await PersonaTenant.CreateLegacyAsync();
        var workflow = await tenant.CreateWorkflowAsync();
        var trigger = Guid.NewGuid();
        using var scope = _factory.Services.CreateScope();
        var runTrigger = scope.ServiceProvider.GetRequiredService<IWorkflowRunTrigger>();

        await Assert.ThrowsAnyAsync<Exception>(() => runTrigger.StartRunAsync(new WorkflowId(workflow), new EnvironmentName("Dev"), new TriggerId(trigger), "fire-1"));

        var row = Assert.Single(await AuditRows.QueryAsync("EventType = 'workflows.trigger.fired' AND WorkflowId = @w", ("@w", workflow)));
        Assert.Equal("Denied", row.Outcome);
        Assert.Contains(row.ReasonCode, new[] { "TRIGGER_NOT_ENABLED", "PermissionMissing" });
        Assert.Equal("Service", row.PrincipalType);
        Assert.Contains("trigger-scheduler", row.AllText, StringComparison.Ordinal);
        Assert.Contains(trigger.ToString(), row.Attributes, StringComparison.Ordinal);
    }

    /// <summary>A permission checker that grants nothing (the trigger-scheduler account without its permission).</summary>
    private sealed class DenyingPermissionChecker : IPrincipalPermissionChecker
    {
        public Task<bool> HasPermissionAsync(CallerPrincipal principal, string permissionCode) => Task.FromResult(false);
    }

    /// <summary>Inserts a trigger row for a workflow.</summary>
    private static Task<Guid> InsertTriggerAsync(Guid workflow, bool enabled) => InsertTriggerCoreAsync(workflow, enabled);

    private static async Task<Guid> InsertTriggerCoreAsync(Guid workflow, bool enabled)
    {
        var trigger = Guid.NewGuid();
        await AuditFlows.ExecAsync("INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Cron', '{}', @E);",
            ("@Trg", trigger), ("@W", workflow), ("@E", enabled));
        return trigger;
    }

    /// <summary>QA-06: with its permission (seeded by migration 0040), an ENABLED trigger of a promoted workflow starts a run: one Granted row with the run id.</summary>
    [Fact]
    public async Task EnabledTrigger_WithThePermission_IsOneGrantedRow_WithTheRunId()
    {
        var tenant = await PersonaTenant.CreateLegacyAsync();
        var checkerId = await TestSupport.CreateLegacyUserWithPersonaAsync(tenant.TenantId, "Admin");
        using var author = await tenant.ClientAsync(_factory, "Admin");
        using var checker = _factory.CreateClient();
        var token = await checker.PostAsJsonAsync("/api/v1/dev-auth/token", new AgentPlatform.WebApiGateway.Api.Contracts.DevTokenHttpRequest(checkerId, tenant.TenantId));
        checker.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await token.Content.ReadFromJsonAsync<AgentPlatform.WebApiGateway.Api.Contracts.DevTokenHttpResponse>())!.AccessToken);
        var project = await AuditFlows.InsertProjectAsync(tenant);
        var (workflow, _) = await AuditFlows.PromotedWorkflowAsync(author, checker, project);
        var trigger = await InsertTriggerAsync(workflow, enabled: true);

        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IWorkflowRunTrigger>().StartRunAsync(new WorkflowId(workflow), new EnvironmentName("Dev"), new TriggerId(trigger), "fire-" + Guid.NewGuid().ToString("N"));
        }

        var row = Assert.Single(await AuditRows.QueryAsync("EventType = 'workflows.trigger.fired' AND WorkflowId = @w", ("@w", workflow)));
        Assert.Equal(("Granted", (string?)null, "Service", (Guid?)tenant.TenantId), (row.Outcome, row.ReasonCode, row.PrincipalType, row.TenantId));
        Assert.NotNull(row.RunId);
        Assert.Equal(1L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM execution.RunHistory WHERE RunId = @R AND TriggerId = @T", ("@R", row.RunId!.Value), ("@T", trigger)));
        Assert.Contains(trigger.ToString(), row.Attributes, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>QA-06: a DISABLED trigger is refused with exactly TRIGGER_NOT_ENABLED.</summary>
    [Fact]
    public async Task DisabledTrigger_IsRefused_WithExactlyTriggerNotEnabled()
    {
        var tenant = await PersonaTenant.CreateLegacyAsync();
        var workflow = await tenant.CreateWorkflowAsync();
        var trigger = await InsertTriggerAsync(workflow, enabled: false);
        using var scope = _factory.Services.CreateScope();
        await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<IWorkflowRunTrigger>().StartRunAsync(new WorkflowId(workflow), new EnvironmentName("Dev"), new TriggerId(trigger), "fire-1"));

        var row = Assert.Single(await AuditRows.QueryAsync("EventType = 'workflows.trigger.fired' AND WorkflowId = @w", ("@w", workflow)));
        Assert.Equal(("Denied", (string?)"TRIGGER_NOT_ENABLED", (Guid?)null), (row.Outcome, row.ReasonCode, row.RunId));
    }

    /// <summary>QA-06: without svc.runs.start-for-trigger the trigger is refused with exactly PermissionMissing (a host whose permission checker grants nothing).</summary>
    [Fact]
    public async Task TriggerWithoutThePermission_IsRefused_WithExactlyPermissionMissing()
    {
        var tenant = await PersonaTenant.CreateLegacyAsync();
        var workflow = await tenant.CreateWorkflowAsync();
        var trigger = await InsertTriggerAsync(workflow, enabled: true);
        await using var denying = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Scoped<IPrincipalPermissionChecker, DenyingPermissionChecker>())));
        using var scope = denying.Services.CreateScope();
        await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<IWorkflowRunTrigger>().StartRunAsync(new WorkflowId(workflow), new EnvironmentName("Dev"), new TriggerId(trigger), "fire-1"));

        var row = Assert.Single(await AuditRows.QueryAsync("EventType = 'workflows.trigger.fired' AND WorkflowId = @w", ("@w", workflow)));
        Assert.Equal(("Denied", (string?)"PermissionMissing"), (row.Outcome, row.ReasonCode));
    }
}
