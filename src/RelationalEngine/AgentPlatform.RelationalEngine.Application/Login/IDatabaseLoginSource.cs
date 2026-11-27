// File: IDatabaseLoginSource.cs
// The ONE seam through which the engine obtains a database login (owner scope item 3; threat model R35, R26, R27, section 9). Exactly one
// implementation is registered per host and a failure NEVER falls through to another source. Tenant, connection, revision and purpose come from the
// run context, the job row or the pinned tool version, never from model arguments (R26). A foreign-tenant connection yields the same refusal as a
// missing one (R27). Today's only implementation is IntegratedSecurityLoginSource (Development only, opt-in); build-connector-credentials will add the
// Broker-backed source that serves auth.placement = database-login (threat model section 9).

namespace AgentPlatform.RelationalEngine.Application.Login;

/// <summary>Why a login is requested; the Broker source leases differently for each.</summary>
public abstract record DatabaseLoginPurpose
{
    /// <summary>A tool call inside a run.</summary>
    /// <param name="RunId">The run.</param>
    /// <param name="NodeKey">The graph node.</param>
    /// <param name="ToolVersionId">The pinned tool version (its copied credential target and scope choose the lease, C19).</param>
    /// <param name="OperationKey">build-project-connections D4: the pinned manifest operation key, sent with the lease so the Broker can check it against a Selected project link; null when none applies.</param>
    public sealed record RunCall(Guid RunId, string NodeKey, Guid ToolVersionId, string? OperationKey = null) : DatabaseLoginPurpose;

    /// <summary>A test-connection job.</summary>
    /// <param name="TestId">The test.</param>
    public sealed record ConnectionTest(Guid TestId) : DatabaseLoginPurpose;

    /// <summary>An introspection job.</summary>
    /// <param name="JobId">The job.</param>
    public sealed record Introspection(Guid JobId) : DatabaseLoginPurpose;

    /// <summary>SE-B02: a query test job (maker-written SELECT, rows returned). Leased for the connection's Active revision only; its own Broker purpose and cap.</summary>
    /// <param name="JobId">The job.</param>
    public sealed record QueryTest(Guid JobId) : DatabaseLoginPurpose;

    /// <summary>build-project-connections-b L2: a write-rights check of a project link revision's own login against the connection's Active destination (no data read). The Broker leases the LINK REVISION's frozen pair; the Runner's host decision is made on the connection's own pair and destination.</summary>
    /// <param name="JobId">The LinkLoginCheck job.</param>
    public sealed record LinkLoginCheck(Guid JobId) : DatabaseLoginPurpose;
}

/// <summary>A request for a login. Ids only; no value from the model.</summary>
/// <param name="TenantId">The run's (or job's) tenant.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The connection revision the login is for.</param>
/// <param name="Purpose">Why the login is needed.</param>
/// <param name="ScopeName">The credential scope name pinned by the tool version (C19), so a Broker-backed source can resolve (tenant, connection, scope) to a login per step and release it by
/// disposing the returned login; null for jobs (test, introspection), where the source reads the scope from the revision. It comes from the pinned tool version, never from model arguments (R26).</param>
/// <param name="Server">The server of the revision's details (from the details row, never from a model argument), so a server-bound source can decide the host policy and stamp the login (W32); null when the caller has none.</param>
/// <param name="Port">The port of the revision's details.</param>
public sealed record DatabaseLoginRequest(Guid TenantId, Guid ConnectionId, Guid RevisionId, DatabaseLoginPurpose Purpose, string? ScopeName = null, string? Server = null, int? Port = null);

/// <summary>The answer: a login, or a refusal code.</summary>
public sealed class DatabaseLoginResult
{
    private DatabaseLoginResult(DatabaseLogin? login, string? refusalCode)
    {
        Login = login;
        RefusalCode = refusalCode;
    }

    /// <summary>The login (the caller disposes it), or null when refused.</summary>
    public DatabaseLogin? Login { get; }

    /// <summary>LOGIN_NOT_CONFIGURED, LOGIN_SOURCE_UNAVAILABLE or LOGIN_REFUSED, or null when a login was returned.</summary>
    public string? RefusalCode { get; }

    /// <summary>True when a login was returned.</summary>
    public bool IsOk => Login is not null;

    /// <summary>Builds a success.</summary>
    /// <param name="login">The login.</param>
    /// <returns>The result.</returns>
    public static DatabaseLoginResult Ok(DatabaseLogin login) => new(login, null);

    /// <summary>Builds a refusal.</summary>
    /// <param name="code">The refusal code.</param>
    /// <returns>The result.</returns>
    public static DatabaseLoginResult Refused(string code) => new(null, code);

    /// <summary>Returns text with no login detail.</summary>
    /// <returns>OK or the refusal code.</returns>
    public override string ToString() => IsOk ? "login:ok" : $"login:refused:{RefusalCode}";
}

/// <summary>Resolves the database login of a connection for one call.</summary>
public interface IDatabaseLoginSource
{
    /// <summary>Resolves a login.</summary>
    /// <param name="request">Tenant, connection, revision and purpose, all from trusted context.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A login the caller must dispose, or a refusal code. Never throws for a refusal.</returns>
    Task<DatabaseLoginResult> ResolveAsync(DatabaseLoginRequest request, CancellationToken cancellationToken);
}
