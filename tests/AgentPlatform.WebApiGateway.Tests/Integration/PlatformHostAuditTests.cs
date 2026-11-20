// File: PlatformHostAuditTests.cs
// Tests of the Platform API host's background-service audit (build-platform-audit; threat note section 6, T10) with the host's REAL registrations and the
// real audit store: the SLA escalation adapter writes approvals.task.escalated as the system principal (Granted with the recipient count, Denied with
// NO_ADMINISTRATOR), and the in-process trigger refuses an unknown trigger with a workflows.trigger.fired Denied row as the trigger-scheduler service.

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;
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
        var tenant = await PersonaTenant.CreateAsync();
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
        var tenant = await PersonaTenant.CreateAsync();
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
}
