// File: RelationalConnectionResolver.cs
// The one place that turns (tenant, connection, revision, purpose) into usable details and a login, shared by the run-time runtime, the test-connection
// service and the discovery service so the ORDER of checks is identical everywhere (threat model R26, R27, R30, R33, R34, R35):
//   1. read the details by (tenant, connection, revision); a foreign, missing or detail-less connection is the SAME CONNECTION_NOT_FOUND and the login
//      source is NEVER called for it (R27);
//   2. apply the target policy to the details (allow-list, shape, TLS) before any login is requested, so a refused target never causes a lease (R30);
//   3. ask the login source; a refusal is returned as its code, with no fallback to another source (R35).
// Every input is a trusted id; nothing here reads model arguments.

using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.Application.Execution;

/// <summary>Where resolution stopped.</summary>
public enum ResolutionStage
{
    /// <summary>Details and a login were resolved.</summary>
    Resolved = 0,

    /// <summary>No details for this tenant, connection and revision (foreign, missing or detail-less).</summary>
    NotFound = 1,

    /// <summary>The target policy refused the details.</summary>
    TargetRefused = 2,

    /// <summary>The login source refused.</summary>
    LoginRefused = 3
}

/// <summary>The outcome of resolving one connection.</summary>
/// <param name="Stage">Where resolution stopped.</param>
/// <param name="Details">The details when resolved, else null.</param>
/// <param name="Login">The login when resolved (the caller disposes it), else null.</param>
/// <param name="Code">The stable code when not resolved, else null.</param>
public sealed record ResolvedConnection(ResolutionStage Stage, ConnectionDetails? Details, DatabaseLogin? Login, string? Code)
{
    /// <summary>True when details and login were resolved.</summary>
    public bool IsResolved => Stage == ResolutionStage.Resolved;
}

/// <summary>Resolves a connection's details and login in the one safe order.</summary>
public sealed class RelationalConnectionResolver
{
    private readonly IRelationalConnectionDetailsReader _details;
    private readonly IDatabaseLoginSource _logins;
    private readonly DatabaseTargetPolicy _policy;

    /// <summary>Creates the resolver.</summary>
    /// <param name="details">Reads details by tenant, connection and revision.</param>
    /// <param name="logins">The one login source of this host.</param>
    /// <param name="policy">The target policy.</param>
    public RelationalConnectionResolver(IRelationalConnectionDetailsReader details, IDatabaseLoginSource logins, DatabaseTargetPolicy policy)
    {
        _details = details;
        _logins = logins;
        _policy = policy;
    }

    /// <summary>The target policy in force (the adapter applies it again after DNS).</summary>
    public DatabaseTargetPolicy Policy => _policy;

    /// <summary>Resolves details then login.</summary>
    /// <param name="tenantId">The run's or job's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="purpose">Why the login is needed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="scopeName">The pinned tool version's credential scope name for a run call (passed to the login source); null for jobs.</param>
    /// <returns>The resolved connection, or the stage and code where it stopped.</returns>
    public async Task<ResolvedConnection> ResolveAsync(Guid tenantId, Guid connectionId, Guid revisionId, DatabaseLoginPurpose purpose, CancellationToken cancellationToken, string? scopeName = null)
    {
        var details = await _details.FindAsync(tenantId, connectionId, revisionId, cancellationToken).ConfigureAwait(false);
        if (details is null)
        {
            return new ResolvedConnection(ResolutionStage.NotFound, null, null, RelationalErrorCodes.ConnectionNotFound);
        }

        var targetProblem = _policy.CheckDetails(details);
        if (targetProblem is not null)
        {
            return new ResolvedConnection(ResolutionStage.TargetRefused, null, null, targetProblem);
        }

        var login = await _logins.ResolveAsync(new DatabaseLoginRequest(tenantId, connectionId, revisionId, purpose, scopeName, details.Server, details.Port), cancellationToken).ConfigureAwait(false);
        return login.IsOk
            ? new ResolvedConnection(ResolutionStage.Resolved, details, login.Login, null)
            : new ResolvedConnection(ResolutionStage.LoginRefused, null, null, login.RefusalCode ?? RelationalErrorCodes.LoginRefused);
    }
}
