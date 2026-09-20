// File: EfCredentialScopeAuthorizationReader.cs
// The real implementation of ICredentialScopeAuthorizationReader, against the real
// registry.CredentialScopeDeclarations table.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;

/// <summary>Checks scope authorization directly against the real <c>registry.CredentialScopeDeclarations</c> table.</summary>
public sealed class EfCredentialScopeAuthorizationReader : ICredentialScopeAuthorizationReader
{
    private readonly CredentialBrokerDbContext _dbContext;

    /// <summary>Creates the reader over the given <see cref="CredentialBrokerDbContext"/>.</summary>
    /// <param name="dbContext">The narrow DbContext mapped to this component's four tables.</param>
    public EfCredentialScopeAuthorizationReader(CredentialBrokerDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Query registry.CredentialScopeDeclarations for a row matching the exact
    ///    (WorkflowVersionId, TargetType, ScopeName) composite key.
    /// 2. Return whether any such row exists - AnyAsync, not a full row fetch, since this is a
    ///    pure existence check.
    /// </remarks>
    public Task<bool> IsScopeAuthorizedAsync(WorkflowVersionId workflowVersionId, CredentialScope scope)
    {
        return _dbContext.CredentialScopeDeclarations
            .AsNoTracking()
            .AnyAsync(r =>
                r.WorkflowVersionId == workflowVersionId.Value &&
                r.TargetType == scope.TargetType &&
                r.ScopeName == scope.ScopeName);
    }
}
