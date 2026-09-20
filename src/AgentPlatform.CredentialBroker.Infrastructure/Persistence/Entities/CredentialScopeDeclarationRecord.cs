// File: CredentialScopeDeclarationRecord.cs
// The EF Core read-mapped shape of registry.CredentialScopeDeclarations
// (data-model-specification.md §4.2) - a pure existence-check table for this component, so
// every column doubles as part of the composite primary key.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>Read-mapped shape of one row in <c>registry.CredentialScopeDeclarations</c>.</summary>
public sealed class CredentialScopeDeclarationRecord
{
    /// <summary>Which workflow version declared this scope (part of the composite primary key).</summary>
    public Guid WorkflowVersionId { get; set; }

    /// <summary>The declared target type (part of the composite primary key).</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>The declared scope name (part of the composite primary key).</summary>
    public string ScopeName { get; set; } = string.Empty;
}
