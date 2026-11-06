// File: AllowedCredentialScopeRecord.cs
// EF Core-mapped persistence shape for registry.AllowedCredentialScopes. Platform-wide reference
// data, so it carries no tenant.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.AllowedCredentialScopes</c>.</summary>
public sealed class AllowedCredentialScopeRecord
{
    /// <summary>The connector target type, for example <c>HttpApi</c>.</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>The scope name, for example <c>invoke</c>.</summary>
    public string ScopeName { get; set; } = string.Empty;
}
