// File: AllowAllLinkGate.cs
// A project link gate that allows every call, for the relational dispatch tests (build-project-connections D4): they prove how a Relational tool reaches the engine runtime, not who may use the
// connection, so they compose the Runner's DefinitionToolRuntime with a gate that lets every call through. The real gate (SqlProjectConnectionLinkGate) is exercised by the AgentRunner tests.

using AgentPlatform.AgentRunner.Application.Interfaces;

namespace AgentPlatform.RelationalEngine.Tests.TestSupport;

/// <summary>A gate that allows every call.</summary>
internal sealed class AllowAllLinkGate : IProjectConnectionLinkGate
{
    /// <inheritdoc/>
    public Task<ProjectLinkGateDecision> CheckAsync(Guid tenantId, Guid runId, Guid connectionId, string? operationKey, CancellationToken cancellationToken) =>
        Task.FromResult(new ProjectLinkGateDecision(ProjectLinkGateResult.Allowed, "Test connection", null));
}
