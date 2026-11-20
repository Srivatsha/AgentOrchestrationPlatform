// File: CredentialHostPolicy.cs
// The implementation of ICredentialHostPolicy and ICredentialScopeBindingReader over the port ICredentialHostListReader (threat model connection-wizard.md section 5.2;
// control W4: fail closed). It adds exactly two things to the pure rules in CredentialHosts.Domain: it reads the scope's list, and it turns ANY failure of that read
// into a refusal (ListUnavailable). There is deliberately NO cache: a list change (an Admin removing an entry) must take effect on the very next decision. A caller that
// makes several decisions inside one call (the Runner paging through one response) may reuse one answer for that call only; this class never does.
//
// Logging: only the exception TYPE of a failed read is logged, never its message (a connection string can appear in one), and never a host, scope or tenant secret.

using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Reads the host list of one credential scope (SQL in production).</summary>
public interface ICredentialHostListReader
{
    /// <summary>Reads the scope's list.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Null when the scope is UNBOUND; otherwise the Active entries (possibly none) of the bound scope. Pending entries are never returned.</returns>
    /// <exception cref="Exception">Any failure to read: the policy turns it into a ListUnavailable refusal.</exception>
    Task<CredentialHostList?> ReadAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}

/// <summary>Decides whether a credential may be sent to a host (see <see cref="ICredentialHostPolicy"/>).</summary>
public sealed class CredentialHostPolicy : ICredentialHostPolicy, ICredentialScopeBindingReader
{
    private readonly ICredentialHostListReader _reader;
    private readonly ILogger<CredentialHostPolicy> _logger;

    /// <summary>Creates the policy.</summary>
    /// <param name="reader">Reads the scope's list.</param>
    /// <param name="logger">Logs a failed read (exception type only).</param>
    public CredentialHostPolicy(ICredentialHostListReader reader, ILogger<CredentialHostPolicy> logger)
    {
        _reader = reader;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A null query host is HostInvalid; a malformed target type or scope name is ScopeInvalid. Nothing is read for either.
    /// 2. Read the list (no cache). Any exception other than cancellation is logged by type and answered ListUnavailable.
    /// 3. Apply the pure decision table.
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

        CredentialHostList? list;
        try
        {
            list = await _reader.ReadAsync(query.TenantId, query.TargetType, query.ScopeName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The credential host list could not be read ({FailureType}); the credential is refused.", ex.GetType().Name);
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ListUnavailable);
        }

        return CredentialHostRules.Decide(query, list);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: a malformed target type or scope name can never have a list (the Admin service refuses to add one, the catalog foreign key and the name check back that up), so it is
    /// reported Unbound without reading anything; otherwise read the list; non-null means Bound; a read failure is Unavailable (type logged only), and callers fail closed.
    /// </remarks>
    public async Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        if (!CredentialHostRules.IsValidScopeName(scopeName) || !CredentialHostRules.IsValidTargetType(targetType))
        {
            return CredentialScopeBindingState.Unbound;
        }

        try
        {
            var list = await _reader.ReadAsync(tenantId, targetType, scopeName, cancellationToken).ConfigureAwait(false);
            return list is null ? CredentialScopeBindingState.Unbound : CredentialScopeBindingState.Bound;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The credential scope binding could not be read ({FailureType}); the caller fails closed.", ex.GetType().Name);
            return CredentialScopeBindingState.Unavailable;
        }
    }
}
