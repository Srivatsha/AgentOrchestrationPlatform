// File: FakeLinkGates.cs
// In-memory IProjectConnectionLinkGate doubles for the Runner's unit tests (build-project-connections D4): AllowAllLinkGate lets every call through (tests of dispatch, delivery or engine behaviour that are not
// about links), and ScriptedLinkGate answers a chosen result and counts its calls, so a test can prove the gate runs FIRST and that a refusal reaches no later step. The REAL gate over the real link tables is
// exercised by Integration/ProjectLinkRunnerTests. Both are fail-closed in spirit only for the test that scripts a refusal; a production host composes SqlProjectConnectionLinkGate.

using AgentPlatform.AgentRunner.Application.Interfaces;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>A gate that allows every call.</summary>
public sealed class AllowAllLinkGate : IProjectConnectionLinkGate
{
    /// <summary>The shared instance.</summary>
    public static readonly AllowAllLinkGate Instance = new();

    /// <inheritdoc/>
    public Task<ProjectLinkGateDecision> CheckAsync(Guid tenantId, Guid runId, Guid connectionId, string? operationKey, CancellationToken cancellationToken) =>
        Task.FromResult(new ProjectLinkGateDecision(ProjectLinkGateResult.Allowed, "Test connection", null));
}

/// <summary>A gate whose answer a test chooses; it records every call.</summary>
public sealed class ScriptedLinkGate : IProjectConnectionLinkGate
{
    /// <summary>The result to answer.</summary>
    public ProjectLinkGateResult Result { get; set; } = ProjectLinkGateResult.Allowed;

    /// <summary>The connection name to answer.</summary>
    public string ConnectionName { get; set; } = "ERP database";

    /// <summary>How many times the gate was asked.</summary>
    public int Calls { get; private set; }

    /// <summary>The operation key of the last call.</summary>
    public string? LastOperationKey { get; private set; }

    /// <inheritdoc/>
    public Task<ProjectLinkGateDecision> CheckAsync(Guid tenantId, Guid runId, Guid connectionId, string? operationKey, CancellationToken cancellationToken)
    {
        Calls++;
        LastOperationKey = operationKey;
        return Task.FromResult(new ProjectLinkGateDecision(Result, ConnectionName, null));
    }
}
