// File: CredentialHostPolicy.cs
// The implementation of ICredentialHostPolicy and ICredentialScopeBindingReader over the port IRevisionBindingReader (owner decision 2026-11-20; build-destination-simplification, decisions
// D1 and D2). It adds exactly two things to the pure rule in CredentialHosts.Domain: it reads the revision's binding from the database (never from the request), and it turns ANY failure of
// that read into a refusal (Unavailable: fail closed). There is deliberately NO cache: a state change (a new Active revision binding the scope, a superseded submission) must take effect on
// the very next decision. A caller that makes several decisions inside one call (the Runner paging through one response) may reuse one answer for that call only; this class never does.
//
// Logging: only the exception TYPE of a failed read is logged, never its message (a connection string can appear in one), and never a host, scope or tenant secret.

using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Reads, server-side, what binds a credential to a destination (SQL in production).</summary>
public interface IRevisionBindingReader
{
    /// <summary>Reads one revision's binding facts.</summary>
    /// <param name="tenantId">The tenant (a revision of another tenant is indistinguishable from a missing one).</param>
    /// <param name="revisionId">The connection revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Null when the revision is unknown to the tenant or its connection is archived; otherwise its status, credential pair, own destination, open-submission flag and the destinations of the OTHER Active revisions that reference the same pair.</returns>
    /// <exception cref="Exception">Any failure to read: the policy turns it into an Unavailable refusal.</exception>
    Task<RevisionBinding?> ReadAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Tells whether any connection revision (any status) of the tenant references the credential pair.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when referenced.</returns>
    /// <exception cref="Exception">Any failure to read.</exception>
    Task<bool> IsScopeReferencedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}

/// <summary>Decides whether a credential may be sent to a destination (see <see cref="ICredentialHostPolicy"/>).</summary>
public sealed class CredentialHostPolicy : ICredentialHostPolicy, ICredentialScopeBindingReader
{
    private readonly IRevisionBindingReader _reader;
    private readonly ILogger<CredentialHostPolicy> _logger;

    /// <summary>Creates the policy.</summary>
    /// <param name="reader">Reads the revision's binding.</param>
    /// <param name="logger">Logs a failed read (exception type only).</param>
    public CredentialHostPolicy(IRevisionBindingReader reader, ILogger<CredentialHostPolicy> logger)
    {
        _reader = reader;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A null destination is HostInvalid; a malformed target type or scope name is ScopeInvalid; no revision id is ConnectionRequired. Nothing is read for any of them.
    /// 2. Read the revision's binding (no cache). Any exception other than cancellation is logged by type and answered Unavailable.
    /// 3. Apply the pure binding rule.
    /// </remarks>
    public async Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
    {
        if (query is null || query.Host is null)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid);
        }

        if (!CredentialHostRules.IsValidScopeName(query.ScopeName) || !CredentialHostRules.IsValidTargetType(query.TargetType))
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeInvalid);
        }

        if (query.RevisionId is not { } revisionId)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ConnectionRequired);
        }

        RevisionBinding? binding;
        try
        {
            binding = await _reader.ReadAsync(query.TenantId, revisionId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The credential destination binding could not be read ({FailureType}); the credential is refused.", ex.GetType().Name);
            return CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable);
        }

        return CredentialHostRules.Decide(query, binding);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: a malformed target type or scope name can never be referenced by a revision, so it is reported Unbound without reading anything; otherwise ask whether any revision of the tenant
    /// references the pair (true is Bound); a read failure is Unavailable (type logged only), and callers fail closed.
    /// </remarks>
    public async Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        if (!CredentialHostRules.IsValidScopeName(scopeName) || !CredentialHostRules.IsValidTargetType(targetType))
        {
            return CredentialScopeBindingState.Unbound;
        }

        try
        {
            return await _reader.IsScopeReferencedAsync(tenantId, targetType, scopeName, cancellationToken).ConfigureAwait(false)
                ? CredentialScopeBindingState.Bound
                : CredentialScopeBindingState.Unbound;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The credential scope usage could not be read ({FailureType}); the caller fails closed.", ex.GetType().Name);
            return CredentialScopeBindingState.Unavailable;
        }
    }
}
