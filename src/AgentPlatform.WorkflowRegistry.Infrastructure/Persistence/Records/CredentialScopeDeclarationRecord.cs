// File: CredentialScopeDeclarationRecord.cs
// EF Core-mapped persistence shape for registry.CredentialScopeDeclarations.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.CredentialScopeDeclarations</c>.</summary>
public sealed class CredentialScopeDeclarationRecord
{
    /// <summary>Part of the composite primary key: the version this declaration belongs to.</summary>
    public Guid WorkflowVersionId { get; set; }

    /// <summary>Part of the composite primary key: the target type.</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>Part of the composite primary key: the scope name.</summary>
    public string ScopeName { get; set; } = string.Empty;
}
