// File: PromotionReadiness.cs
// Answers "could this version be promoted, and what credentials would it get?" for both the promote
// path and the read the Promote panel makes, so what the approver is shown and what is enforced
// cannot disagree.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>Checks a graph against the promotion rules, reading the allowed scopes from the database.</summary>
internal static class PromotionReadiness
{
    /// <summary>Runs the check.</summary>
    /// <param name="db">The context the allowed scopes are read through.</param>
    /// <param name="graph">The graph to check.</param>
    /// <returns>The blocking problems, and the credential scopes the graph would be granted.</returns>
    public static async Task<PromotionCheck> CheckAsync(WorkflowRegistryDbContext db, WorkflowGraphDocument graph)
    {
        var allowed = await db.AllowedCredentialScopes.AsNoTracking()
            .Select(s => new { s.TargetType, s.ScopeName })
            .ToListAsync()
            .ConfigureAwait(false);

        var issues = PromotionGraphValidator.Validate(graph, allowed.Select(s => (s.TargetType, s.ScopeName)).ToList());
        var scopes = CredentialScopeDeriver.Derive(graph)
            .OrderBy(s => s.TargetType, StringComparer.Ordinal)
            .ThenBy(s => s.ScopeName, StringComparer.Ordinal)
            .Select(s => new CredentialScopeUse(s.TargetType, s.ScopeName))
            .ToList();

        return new PromotionCheck(issues, scopes);
    }
}
