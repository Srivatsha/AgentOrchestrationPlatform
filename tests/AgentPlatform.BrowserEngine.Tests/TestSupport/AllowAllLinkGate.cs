// File: AllowAllLinkGate.cs
// A project link gate that allows every call, for the live marker sweep (build-project-connections D4): that test is about browser secrets never reaching evidence, not about links, so it composes the
// Runner's DefinitionToolRuntime with a gate that lets every call through. The real gate (SqlProjectConnectionLinkGate) is exercised by the AgentRunner tests.

using AgentPlatform.AgentRunner.Application.Interfaces;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>A gate that allows every call.</summary>
internal sealed class AllowAllLinkGate : IProjectConnectionLinkGate
{
    /// <inheritdoc/>
    public Task<ProjectLinkGateDecision> CheckAsync(Guid tenantId, Guid runId, Guid connectionId, string? operationKey, CancellationToken cancellationToken) =>
        Task.FromResult(new ProjectLinkGateDecision(ProjectLinkGateResult.Allowed, "Test connection", null));
}
