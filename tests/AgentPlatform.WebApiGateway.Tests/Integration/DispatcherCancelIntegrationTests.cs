// File: DispatcherCancelIntegrationTests.cs
// The real DurableTaskWorkflowRunDispatcher against a real task hub (the Gateway tests' private schema):
// a freshly dispatched run is reported Dispatched (the engine has it Pending, nobody has claimed it),
// the cancel event is raised for a real instance, a run with no instance reports "no instance" so the
// caller can fall back, and the event name matches the one the Runner's orchestration waits for.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-store tests of the dispatcher's cancel and status behaviour.</summary>
public sealed class DispatcherCancelIntegrationTests
{
    /// <summary>The same string the Runner's WorkflowOrchestration.RunCancelRequestedEventName holds; a rename on either side silently breaks cancel, so both are pinned.</summary>
    [Fact]
    public void CancelEventName_IsPinned() => Assert.Equal("RunCancelRequested", DurableTaskWorkflowRunDispatcher.RunCancelRequestedEventName);

    /// <summary>An instance nobody has claimed is Dispatched; raising cancel on it writes a real event; an unknown run has no instance to signal.</summary>
    [Fact]
    public async Task TryRaiseCancel_RaisesForARealInstance_AndReportsNoneForAnUnknownRun()
    {
        using var root = TestSupport.BuildServiceProvider();
        using var scope = root.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IWorkflowRunDispatcher>();
        var runId = RunId.New();

        await dispatcher.DispatchAsync(runId, new WorkflowVersionId(Guid.NewGuid()), "{}");
        var (status, _) = await dispatcher.GetStatusAsync(runId);
        var raised = await dispatcher.TryRaiseCancelAsync(runId);
        var unknown = await dispatcher.TryRaiseCancelAsync(RunId.New());

        Assert.Equal(RunStatus.Dispatched, status);
        Assert.True(raised);
        Assert.False(unknown);

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {TestSupport.DtfSchemaName}.NewEvents WHERE InstanceID = @Id AND Name = 'RunCancelRequested';";
        command.Parameters.AddWithValue("@Id", runId.ToString());
        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
    }
}
