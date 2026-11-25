// File: CredentialHostBinding.cs
// What the HTTP engine needs to decide again, for EVERY page URL (C33), whether a credential may go to a destination (owner decision 2026-11-20, which supersedes build-connection-wizard W10 and the threat model
// connection-wizard.md 5.2): the policy, the tenant, the credential pair and the revision state. A thin helper over ICredentialHostPolicy; no I/O of its own and no HTTP type
// (this Application project must never reference System.Net.Http: the manifest validator's no-fetch test enforces it). The matching request option the connect callback asserts,
// ConnectorRequestOptions.CredentialBoundHost, lives in the Infrastructure project next to the engine and the callback.

using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>The decision context the HTTP engine uses for every request that carries a credential.</summary>
/// <param name="Policy">The host policy.</param>
/// <param name="TenantId">The run's tenant (from the run's own records, never a request).</param>
/// <param name="TargetType">The credential target type of the tool.</param>
/// <param name="ScopeName">The credential scope name of the tool.</param>
/// <param name="RevisionState">The state of the connection revision the call runs on (Active for a run call).</param>
/// <param name="Purpose">Why the credential is wanted (RunCall).</param>
/// <param name="RevisionId">The connection revision the call runs on (the binding rule reads the approved destination from its row).</param>
public sealed record CredentialHostGuard(
    ICredentialHostPolicy Policy, Guid TenantId, string TargetType, string ScopeName, CredentialRevisionState RevisionState, CredentialHostPurpose Purpose, Guid? RevisionId = null)
{
    /// <summary>Decides whether the credential may be sent to the destination of <paramref name="uri"/> right now.</summary>
    /// <param name="uri">The final request URL of one page.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The host (for the connect-time assertion) and the decision; an un-normalisable URL is a HostInvalid refusal with a null host.</returns>
    /// <remarks>Steps: normalise the URL's destination (HostInvalid when it cannot be); ask the policy with the guard's tenant, scope, state and purpose. No cache: one question per page.</remarks>
    public async Task<(CredentialHost? Host, CredentialHostDecision Decision)> DecideAsync(Uri uri, CancellationToken cancellationToken)
    {
        var host = CredentialHostNormalizer.FromUrl(uri).Value;
        if (host is null)
        {
            return (null, CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid));
        }

        var decision = await Policy.EvaluateAsync(new CredentialHostQuery(TenantId, TargetType, ScopeName, host, RevisionState, Purpose, RevisionId), cancellationToken).ConfigureAwait(false);
        return (host, decision);
    }
}
