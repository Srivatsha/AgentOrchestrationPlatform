// File: CredentialLoginPorts.cs
// The ports, models and the coded exception of "logins by name" (build-browser-connection-wizard A3/A4). The service (CredentialLoginService) depends on these only; the SQL stores live in
// CredentialHosts.Infrastructure and the vault, audit, project-access and asset-creation adapters are composed by the Platform API host. No model here holds a secret except
// LoginCredentials, which prints a fixed marker and is dropped as soon as the vault write returns. Nothing here names a vault.

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>The username and password of a login, in memory only for the duration of one request. Prints a fixed marker, never a value.</summary>
public sealed class LoginCredentials
{
    /// <summary>Creates the pair.</summary>
    /// <param name="username">The username.</param>
    /// <param name="password">The password.</param>
    public LoginCredentials(string? username, string? password)
    {
        Username = username;
        Password = password;
    }

    /// <summary>Gets the username (never log it).</summary>
    public string? Username { get; }

    /// <summary>Gets the password (never log it).</summary>
    public string? Password { get; }

    /// <summary>Returns a fixed marker so an accidental interpolation, log call or exception message cannot print a value.</summary>
    /// <returns>The marker.</returns>
    public override string ToString() => "[redacted login]";
}

/// <summary>A refusal of a login operation, with a fixed machine-readable code. The message never holds a username, password, vault path or secret name.</summary>
public sealed class CredentialLoginException : Exception
{
    /// <summary>Creates the refusal.</summary>
    /// <param name="code">The fixed code (LOGIN_INVALID, LOGIN_TYPE_NOT_SUPPORTED, LOGIN_NAME_TAKEN, LOGIN_SCOPE_EXHAUSTED, LOGIN_RATE_LIMITED, LOGIN_STORE_NOT_CONFIGURED, ... or NOT_FOUND).</param>
    /// <param name="status">The HTTP status the code maps to (400, 404, 409, 429, 501, 503).</param>
    /// <param name="message">A fixed, plain message.</param>
    /// <param name="field">For LOGIN_INVALID, the name of the offending field (never its value).</param>
    public CredentialLoginException(string code, int status, string message, string? field = null)
        : base(message)
    {
        Code = code;
        Status = status;
        Field = field;
    }

    /// <summary>Gets the fixed code.</summary>
    public string Code { get; }

    /// <summary>Gets the HTTP status.</summary>
    public int Status { get; }

    /// <summary>Gets the offending field name, or null.</summary>
    public string? Field { get; }

    /// <summary>Gets or sets a value indicating whether the service already wrote this refusal's audit record (the host then adds none).</summary>
    public bool AuditWritten { get; set; }
}

/// <summary>What the Console may offer: whether a login can be added here, and why not.</summary>
/// <param name="CanAdd">True when the platform has a login store.</param>
/// <param name="Reason">A fixed code (LOGIN_STORE_NOT_CONFIGURED) when <paramref name="CanAdd"/> is false, else null.</param>
public sealed record CredentialLoginCapabilities(bool CanAdd, string? Reason);

/// <summary>One saved login as the picker lists it: a Credential asset, never a value.</summary>
/// <param name="AssetId">The Credential asset id.</param>
/// <param name="Name">The asset name.</param>
/// <param name="ProjectId">The owning project, or null for a tenant-wide asset.</param>
/// <param name="TargetType">The target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="ConnectionCount">How many of the tenant's non-archived connections use the pair.</param>
/// <param name="ActiveConnectionCount">How many of the tenant's connections (archived ones too) have an Active revision that uses the pair; replacing the login of such a pair needs connectors.publish (SE-L01).</param>
public sealed record SavedLogin(Guid AssetId, string Name, Guid? ProjectId, string TargetType, string ScopeName, int ConnectionCount, int ActiveConnectionCount = 0);

/// <summary>The answer to adding a login.</summary>
/// <param name="AssetId">The new Credential asset.</param>
/// <param name="LoginName">Its name.</param>
/// <param name="TargetType">The derived target type.</param>
/// <param name="ScopeName">The derived scope name.</param>
public sealed record StoredLogin(Guid AssetId, string LoginName, string TargetType, string ScopeName);

/// <summary>A Credential asset row read for the login routes.</summary>
/// <param name="AssetId">The asset id.</param>
/// <param name="Name">The asset name.</param>
/// <param name="ProjectId">The owning project, or null.</param>
/// <param name="TargetType">The credential target type.</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="ConnectionCount">Connections using the pair (0 when not computed).</param>
/// <param name="ActiveConnectionCount">Connections (archived ones too) with an Active revision that uses the pair.</param>
public sealed record CredentialAssetRow(Guid AssetId, string Name, Guid? ProjectId, string TargetType, string ScopeName, int ConnectionCount, int ActiveConnectionCount = 0);

/// <summary>The state of a scope name in the registry, for derivation.</summary>
public enum LoginScopeState
{
    /// <summary>Not on the platform list and not registered by the tenant: usable.</summary>
    Free,

    /// <summary>On the platform list, or registered by the tenant with a login written: taken.</summary>
    Taken,

    /// <summary>Registered by the tenant but no login was ever written (an earlier attempt failed before the write): reusable.</summary>
    ReservedUnwritten,
}

/// <summary>The tenant's scope registry (security.TenantCredentialScopes) as the login service uses it.</summary>
public interface ICredentialLoginScopes
{
    /// <summary>Reads a scope name's state for the tenant (the platform list counts as taken, so a login can never squat a platform scope).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="targetType">Browser, Relational or Mailbox.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The state.</returns>
    Task<LoginScopeState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Reserves the scope for the tenant (inserts the registry row).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller (CreatedBy).</param>
    /// <param name="targetType">Browser, Relational or Mailbox.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the row was inserted now; false when it already existed (a concurrent add).</returns>
    Task<bool> TryReserveAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Records that the login was stored (LoginWrittenBy, LoginWrittenAt).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="targetType">Browser, Relational or Mailbox.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task MarkLoginWrittenAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Records that the login was REPLACED (LoginWrittenBy and LoginWrittenAt as for any write, plus LoginReplacedBy and LoginReplacedAt so the Console can show the marker).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="targetType">Browser, Relational or Mailbox.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task MarkLoginReplacedAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Takes the exclusive per-(tenant, target type, scope) lock that serialises an add from reserving the scope through marking its login written (SE-L03).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="targetType">Browser, Relational or Mailbox.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A handle that releases the lock when disposed, or null when another add holds it (the caller answers LOGIN_SCOPE_CONFLICT; nothing waits).</returns>
    Task<IAsyncDisposable?> TryLockAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Tells whether the pair is a scope THIS tenant registered (the only scopes a login may be replaced for; a platform-list scope or another tenant's row is false).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the tenant's own row exists.</returns>
    Task<bool> IsTenantRegisteredAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}

/// <summary>Reads Credential assets for the login routes (read only; tenant filtered in SQL).</summary>
public interface ICredentialLoginAssetReader
{
    /// <summary>Lists the tenant's Credential assets of one target type (tenant-wide and project ones; the service filters by project access).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="targetType">Browser, Relational or Mailbox.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The rows with their connection counts.</returns>
    Task<IReadOnlyList<CredentialAssetRow>> ListAsync(Guid tenantId, string targetType, CancellationToken cancellationToken);

    /// <summary>Finds one Credential asset of the tenant by id.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="assetId">The asset id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The row, or null when missing, another tenant's, or not a Credential asset.</returns>
    Task<CredentialAssetRow?> FindAsync(Guid tenantId, Guid assetId, CancellationToken cancellationToken);

    /// <summary>Finds the tenant-wide (no project) asset of a name, of any type.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="name">The asset name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The asset id, or null when the name is free.</returns>
    Task<Guid?> FindTenantAssetIdByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken);
}

/// <summary>Creates the tenant-default Credential asset through the Assets service's own application port.</summary>
public interface ICredentialLoginAssetCreator
{
    /// <summary>Creates a tenant-wide Credential asset (target type and scope name only, never a secret).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="name">The asset name.</param>
    /// <param name="targetType">The derived target type.</param>
    /// <param name="scopeName">The derived scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new asset id.</returns>
    /// <exception cref="CredentialLoginException">LOGIN_NAME_TAKEN when the name was taken concurrently.</exception>
    Task<Guid> CreateAsync(Guid tenantId, string name, string targetType, string scopeName, CancellationToken cancellationToken);
}

/// <summary>Project reach of the caller (the host implements it over IProjectAccessPolicy; a second membership check is never written here).</summary>
public interface ICredentialLoginProjectAccess
{
    /// <summary>Tells whether the caller may reach a project (a member or a tenant Admin).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when reachable; missing, foreign and not-a-member are all false.</returns>
    Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken);
}

/// <summary>The write-only vault the logins go to (the host implements it over ICredentialSecretWriter; there is no read method).</summary>
public interface ICredentialLoginVault
{
    /// <summary>Gets a value indicating whether the platform has a login store (CredentialLogins:Store).</summary>
    bool CanStore { get; }

    /// <summary>Stores or replaces the login of (tenant, target, scope).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="targetType">The derived target type.</param>
    /// <param name="scopeName">The derived scope name.</param>
    /// <param name="credentials">The username and password (dropped by the caller right after).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task StoreAsync(Guid tenantId, string targetType, string scopeName, LoginCredentials credentials, CancellationToken cancellationToken);
}

/// <summary>Which login operation an audit record is about.</summary>
public enum LoginAuditAction
{
    /// <summary>A login was added (credentials.login.stored).</summary>
    Stored,

    /// <summary>A login was replaced (credentials.login.replaced).</summary>
    Replaced,
}

/// <summary>The outcome of an audit record.</summary>
public enum LoginAuditOutcome
{
    /// <summary>The operation was allowed and is about to be applied (written first, required).</summary>
    Granted,

    /// <summary>The operation was refused.</summary>
    Denied,

    /// <summary>The operation failed after its Granted record.</summary>
    Error,
}

/// <summary>One audit record of a login operation: ids, the fixed vocabulary of the target type and the derived scope name only; never a username, password, vault path or secret name.</summary>
/// <param name="Action">Stored or Replaced.</param>
/// <param name="Outcome">Granted, Denied or Error.</param>
/// <param name="ReasonCode">The fixed reason code for Denied and Error.</param>
/// <param name="TenantId">The caller's tenant.</param>
/// <param name="TargetType">The derived target type, when known.</param>
/// <param name="ScopeName">The derived scope name, when known.</param>
/// <param name="AssetId">The Credential asset id, when known.</param>
/// <param name="ActiveConnectionCount">For a replace: how many connections have an Active revision using the pair (a count only, SE-L01); null when not known.</param>
public sealed record LoginAuditEvent(LoginAuditAction Action, LoginAuditOutcome Outcome, string? ReasonCode, Guid TenantId, string? TargetType, string? ScopeName, Guid? AssetId, int? ActiveConnectionCount = null);

/// <summary>Writes the login audit records (the host implements it over the shared audit writer).</summary>
public interface ICredentialLoginAudit
{
    /// <summary>Appends one record.</summary>
    /// <param name="auditEvent">The record.</param>
    /// <param name="required">True for the Granted record written before the effect: a failure propagates and nothing is applied. False: best effort (a failure is logged by exception type).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task RecordAsync(LoginAuditEvent auditEvent, bool required, CancellationToken cancellationToken);

    /// <summary>Tells the host's audited-endpoint pipeline that this request writes no record at all (a refusal beyond the refused-attempt budget, SE-L05), so the pipeline adds none either.</summary>
    void SuppressPipelineRecord();
}

/// <summary>Limits how often logins may be added or replaced.</summary>
public interface ICredentialLoginRateLimiter
{
    /// <summary>Counts one attempt and tells whether it is within the limits (per user and per tenant).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <returns>False when a limit is exceeded (the attempt is then not counted again).</returns>
    bool TryAcquire(Guid tenantId, Guid userId);

    /// <summary>Tells whether the user has used up the budget of REFUSED attempts (validation failures, 404s, refusals): checked first, before any other work (SE-L05).</summary>
    /// <param name="userId">The caller.</param>
    /// <returns>True when the budget is spent: the request is answered 429 and nothing is audited.</returns>
    bool RefusalBudgetExhausted(Guid userId);

    /// <summary>Counts one refused attempt against the user's refusal budget.</summary>
    /// <param name="userId">The caller.</param>
    void RecordRefusal(Guid userId);
}
