// File: ICredentialScopeAuthorizationReader.cs
// A read port over the real registry.CredentialScopeDeclarations table - what a workflow
// version declared at authoring time, owned by the Workflow Registry chunk. See
// IRunHistoryReader.cs's header for why this is its own narrow interface.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Read-only access to <c>registry.CredentialScopeDeclarations</c>, for the policy evaluator's second check.</summary>
public interface ICredentialScopeAuthorizationReader
{
    /// <summary>
    /// Checks whether a workflow version declared authorization for a given scope at authoring time.
    /// </summary>
    /// <param name="workflowVersionId">The workflow version the run is executing.</param>
    /// <param name="scope">The scope being requested at runtime.</param>
    /// <returns><see langword="true"/> only if a matching declaration row exists.</returns>
    Task<bool> IsScopeAuthorizedAsync(WorkflowVersionId workflowVersionId, CredentialScope scope);
}
