// File: CredentialScopeCatalog.cs
// The read port behind the credential PICKER of the connection wizard (GET /api/v1/credential-scopes): the platform's catalog of credential scopes (registry.AllowedCredentialScopes) with the
// number of Active connection revisions of the caller's tenant that use each one. Read-only. The picker used to also show each scope's allowed-hosts list; that list is retired (owner
// decision 2026-11-20): a credential goes only to the destination of the connection a second person approved.

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>One catalog credential scope as the picker shows it.</summary>
/// <param name="TargetType">The target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="ActiveConnectionCount">Active connection revisions of the tenant that use the scope.</param>
public sealed record CredentialScopeCatalogEntry(string TargetType, string ScopeName, int ActiveConnectionCount);

/// <summary>Lists the platform's credential scope catalog for a tenant.</summary>
public interface ICredentialScopeCatalog
{
    /// <summary>Lists the catalog scopes with the tenant's Active use counts.</summary>
    /// <param name="tenantId">The tenant (from the validated token).</param>
    /// <param name="targetType">An optional target type filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The scopes, most used first, then by target type and name.</returns>
    Task<IReadOnlyList<CredentialScopeCatalogEntry>> ListAsync(Guid tenantId, string? targetType, CancellationToken cancellationToken);
}
