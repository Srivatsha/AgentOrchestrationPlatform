// File: CredentialScopeDeclaration.cs
// Domain shape for one registry.CredentialScopeDeclarations row - what credential scopes a given
// workflow version is authorized to request at runtime. Written by this component (declared
// alongside a draft's graph document); read exclusively by the Credential Broker's own policy
// check (build-credential-broker, a concurrent Tier 2 sibling) - never the other way around.

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>One declared (target type, scope name) pair a workflow version may request a
/// credential lease for.</summary>
public sealed class CredentialScopeDeclaration
{
    /// <summary>The version this declaration belongs to.</summary>
    public ValueObjects.WorkflowVersionId WorkflowVersionId { get; }

    /// <summary>The kind of target this scope applies to (e.g. <c>"HttpConnector"</c>,
    /// <c>"MainframeSession"</c>) - opaque to this component, defined by the Credential Broker's
    /// own scope taxonomy.</summary>
    public string TargetType { get; }

    /// <summary>The scope name being declared (e.g. <c>"orders.read"</c>).</summary>
    public string ScopeName { get; }

    /// <summary>
    /// Creates a credential scope declaration.
    /// </summary>
    /// <param name="workflowVersionId">The version this declaration belongs to.</param>
    /// <param name="targetType">Non-empty target type.</param>
    /// <param name="scopeName">Non-empty scope name.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="targetType"/> or
    /// <paramref name="scopeName"/> is null/whitespace.</exception>
    public CredentialScopeDeclaration(ValueObjects.WorkflowVersionId workflowVersionId, string targetType, string scopeName)
    {
        if (string.IsNullOrWhiteSpace(targetType))
        {
            throw new ArgumentException("Target type must not be null or blank.", nameof(targetType));
        }

        if (string.IsNullOrWhiteSpace(scopeName))
        {
            throw new ArgumentException("Scope name must not be null or blank.", nameof(scopeName));
        }

        WorkflowVersionId = workflowVersionId;
        TargetType = targetType;
        ScopeName = scopeName;
    }
}
