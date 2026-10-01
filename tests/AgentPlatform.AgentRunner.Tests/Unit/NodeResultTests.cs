// File: NodeResultTests.cs
// Unit tests for NodeResult's own routing-projection logic - in particular that
// RoutingOutcome throws (rather than returning a misleading default) while Status is still
// AwaitingExternalEvent, which is exactly the invariant WorkflowOrchestration.cs's generic
// external-event handling depends on never being violated.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;

using Xunit;

/// <summary>Exercises <see cref="NodeResult"/>'s factory methods and <see cref="NodeResult.RoutingOutcome"/>.</summary>
public sealed class NodeResultTests
{
    /// <summary>A Succeeded result routes to <see cref="NodeOutcome.Succeeded"/>.</summary>
    [Fact]
    public void RoutingOutcome_Succeeded_MapsToSucceeded()
    {
        var result = NodeResult.Succeeded("n1", null, null);

        Assert.Equal(NodeOutcome.Succeeded, result.GetRoutingOutcome());
    }

    /// <summary>A Failed result routes to <see cref="NodeOutcome.Failed"/>.</summary>
    [Fact]
    public void RoutingOutcome_Failed_MapsToFailed()
    {
        var result = NodeResult.Failed("n1", NodeErrorCategory.Transient, "boom");

        Assert.Equal(NodeOutcome.Failed, result.GetRoutingOutcome());
    }

    /// <summary>
    /// Asking for a routing decision before the external-event wait has resolved is a programming
    /// error that must surface loudly - never silently corrupt the graph walk with a default.
    /// </summary>
    [Fact]
    public void RoutingOutcome_AwaitingExternalEvent_Throws()
    {
        var result = NodeResult.AwaitingExternalEvent("n1", "ApprovalResolved", "waiting");

        Assert.Throws<InvalidOperationException>(() => result.GetRoutingOutcome());
    }

    /// <summary>A Failed result built via the factory always carries its category and message.</summary>
    [Fact]
    public void Failed_CarriesCategoryAndMessage()
    {
        var result = NodeResult.Failed("n1", NodeErrorCategory.CredentialFailure, "no credential");

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.CredentialFailure, result.ErrorCategory);
        Assert.Equal("no credential", result.ErrorMessage);
    }
}
