// File: CredentialHostBinding.cs
// The Runner-side pieces of "a credential is delivered only to a host on its scope's allowed list" that the HTTP engine and the connect callback share
// (build-connection-wizard W10; threat model connection-wizard.md 5.2):
//   * ConnectorRequestOptions.CredentialBoundHost   the host the engine decided the credential may go to. The engine puts it in HttpRequestMessage.Options whenever a credential
//                                                   is attached; the SSRF-safe connect callback compares it with the socket's actual destination BEFORE any DNS resolution and
//                                                   refuses a mismatch (HostBindingMismatch), so a decision made on one host can never be spent on another.
//   * CredentialHostGuard                           what the engine needs to decide again on EVERY page URL (C33): the policy, the tenant, the credential pair and the revision state.
// Pure data and a thin helper over ICredentialHostPolicy; no I/O of its own.

using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>Keys of <see cref="HttpRequestMessage.Options"/> the connector engines and the connect callback agree on.</summary>
public static class ConnectorRequestOptions
{
    /// <summary>The host (normalised name and port) a credential attached to this request may be sent to; checked by the connect callback against the socket's destination.</summary>
    public static readonly HttpRequestOptionsKey<CredentialHost> CredentialBoundHost = new("AgentPlatform.CredentialBoundHost");
}

/// <summary>The decision context the HTTP engine uses for every request that carries a credential.</summary>
/// <param name="Policy">The host policy.</param>
/// <param name="TenantId">The run's tenant (from the run's own records, never a request).</param>
/// <param name="TargetType">The credential target type of the tool.</param>
/// <param name="ScopeName">The credential scope name of the tool.</param>
/// <param name="RevisionState">The state of the connection revision the call runs on (Active for a run call).</param>
/// <param name="Purpose">Why the credential is wanted (RunCall).</param>
public sealed record CredentialHostGuard(
    ICredentialHostPolicy Policy, Guid TenantId, string TargetType, string ScopeName, CredentialRevisionState RevisionState, CredentialHostPurpose Purpose)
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

        var decision = await Policy.EvaluateAsync(new CredentialHostQuery(TenantId, TargetType, ScopeName, host, RevisionState, Purpose), cancellationToken).ConfigureAwait(false);
        return (host, decision);
    }
}
