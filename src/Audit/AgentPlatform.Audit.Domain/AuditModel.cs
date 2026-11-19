// File: AuditModel.cs
// The shared audit event model: the enums, the caller context (who called, from where, which process answered), the event a component
// appends, and the stored record (the event plus its hash-chain linkage). Everything here is plain data; the rules that decide what may be
// stored live in AuditEventTypeCatalog and AuditSecretGuard, and the chain arithmetic in AuditHashing.
//
// Personal data: the model carries the USER ID and the persona names held at the time, never an email, a display name or an IP-derived name.
// The audit table is append-only, so personal data written there could not be erased; the user id resolves to the person through IdentityAccess,
// which can erase the person while the audit row stays meaningful (docs/audit.md, "Personal data").

namespace AgentPlatform.Audit.Domain;

/// <summary>The result of the audited decision.</summary>
public enum AuditOutcome
{
    /// <summary>The action was allowed or completed.</summary>
    Granted = 0,

    /// <summary>The action was refused (policy, authentication, authorization).</summary>
    Denied = 1,

    /// <summary>The action failed for a reason that is not a policy decision.</summary>
    Error = 2,
}

/// <summary>What kind of caller the event is attributed to.</summary>
public enum AuditPrincipalType
{
    /// <summary>No validated identity (an authentication failure, or no token).</summary>
    Anonymous = 0,

    /// <summary>A person.</summary>
    User = 1,

    /// <summary>A registered service account, or a platform process acting as itself (client id "system:&lt;service&gt;").</summary>
    Service = 2,
}

/// <summary>
/// Who called and which process answered, captured once per request (or built explicitly for a background job). The network fields come from the
/// real connection; the identity fields only from VALIDATED claims. <see cref="CallerHostReported"/> is what the token said, never verified.
/// </summary>
public sealed record AuditCallerContext
{
    /// <summary>Gets the correlation id of the request (the ASP.NET request id, or a caller-chosen id for a job).</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Gets the W3C trace id of the current activity, when there is one.</summary>
    public string? TraceId { get; init; }

    /// <summary>Gets the kind of caller.</summary>
    public AuditPrincipalType PrincipalType { get; init; } = AuditPrincipalType.Anonymous;

    /// <summary>Gets the tenant of the validated token, when there is one (authentication failures have none).</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Gets the service account id, when the host resolved one.</summary>
    public Guid? ServiceAccountId { get; init; }

    /// <summary>Gets the service client id from the validated token.</summary>
    public string? ClientId { get; init; }

    /// <summary>Gets the user id from the validated token (never the email).</summary>
    public Guid? UserId { get; init; }

    /// <summary>Gets the persona name(s) the user held when the event happened.</summary>
    public string? PersonaAtTime { get; init; }

    /// <summary>Gets the token id (<c>jti</c>). Never the <c>kid</c>.</summary>
    public string? TokenId { get; init; }

    /// <summary>Gets the token issuer (<c>iss</c>) from the validated token.</summary>
    public string? TokenIssuer { get; init; }

    /// <summary>Gets the token audience (<c>aud</c>) from the validated token.</summary>
    public string? TokenAudience { get; init; }

    /// <summary>Gets the remote address of the connection that reached this process (the real peer, never a header).</summary>
    public string? CallerIp { get; init; }

    /// <summary>Gets the client address a trusted proxy reported (right-most untrusted hop of X-Forwarded-For); null unless the peer is a configured trusted proxy.</summary>
    public string? ForwardedFor { get; init; }

    /// <summary>Gets the host name the caller put in its signed <c>host</c> claim. REPORTED, not verified: the signer asserted it, nothing resolved it.</summary>
    public string? CallerHostReported { get; init; }

    /// <summary>Gets the user agent header, truncated and stripped of control characters.</summary>
    public string? UserAgent { get; init; }

    /// <summary>Gets the machine name of the process that answered.</summary>
    public string? CalledMachine { get; init; }

    /// <summary>Gets the process id of the process that answered.</summary>
    public int? CalledProcessId { get; init; }

    /// <summary>Gets the logical service name that answered (for example <c>credential-broker</c>).</summary>
    public string? CalledService { get; init; }

    /// <summary>Gets the version of the service that answered.</summary>
    public string? CalledServiceVersion { get; init; }

    /// <summary>Gets the listening address and path that was called (no query string).</summary>
    public string? CalledEndpoint { get; init; }
}

/// <summary>One audit event as a component writes it: what happened, to what, with what outcome. The caller context is merged in by the writer.</summary>
public sealed record AuditEvent
{
    /// <summary>Gets the category (credentials, approvals, publishing, membership, audit, ...). Must match the event type's registered category.</summary>
    public required string Category { get; init; }

    /// <summary>Gets the event type (for example <c>broker.lease.granted</c>). Must be registered in the catalog.</summary>
    public required string EventType { get; init; }

    /// <summary>Gets the outcome of the decision.</summary>
    public AuditOutcome Outcome { get; init; } = AuditOutcome.Granted;

    /// <summary>Gets the machine-readable reason (a deny reason, an error code); not free text.</summary>
    public string? ReasonCode { get; init; }

    /// <summary>Gets the tenant the event concerns; falls back to the caller context's tenant.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Gets the project, when the event concerns one.</summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Gets the run id. Not a foreign key: a denial for an unknown run is still audited.</summary>
    public Guid? RunId { get; init; }

    /// <summary>Gets the workflow id.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Gets the workflow version id.</summary>
    public Guid? WorkflowVersionId { get; init; }

    /// <summary>Gets the workflow node id.</summary>
    public string? NodeId { get; init; }

    /// <summary>Gets the system a connector or credential targets (a host-free label such as the connector id).</summary>
    public string? TargetSystem { get; init; }

    /// <summary>Gets the credential target type.</summary>
    public string? TargetType { get; init; }

    /// <summary>Gets the tenant-bound credential scope name.</summary>
    public string? ScopeName { get; init; }

    /// <summary>Gets the role (a dynamic credential role).</summary>
    public string? Role { get; init; }

    /// <summary>Gets the lease id.</summary>
    public Guid? LeaseId { get; init; }

    /// <summary>Gets the TTL the caller asked for, in seconds.</summary>
    public int? RequestedTtlSeconds { get; init; }

    /// <summary>Gets the TTL that was granted, in seconds.</summary>
    public int? GrantedTtlSeconds { get; init; }

    /// <summary>Gets the vault provider NAME only (never a path).</summary>
    public string? VaultProvider { get; init; }

    /// <summary>Gets how long the audited operation took, in milliseconds.</summary>
    public int? DurationMs { get; init; }

    /// <summary>Gets the event-specific attributes; every name must be allow-listed for the event type.</summary>
    public IReadOnlyDictionary<string, object?> Attributes { get; init; } = new Dictionary<string, object?>();

    /// <summary>Gets an explicit caller context; when null the ambient one (HTTP request, job scope, or the system) is used.</summary>
    public AuditCallerContext? Caller { get; init; }

    /// <summary>Gets the time of the event; defaults to the writer's clock.</summary>
    public DateTimeOffset? OccurredAt { get; init; }
}

/// <summary>A fully built, truncated, validated row that is not yet chained: the record without ChainId, Sequence, PrevHash and Hash.</summary>
/// <param name="Template">The record with every event and caller column set (chain columns left at their defaults).</param>
/// <param name="Loggable">The attribute values the structured log line may carry.</param>
public sealed record AuditRecordDraft(AuditRecord Template, IReadOnlyDictionary<string, object> Loggable);

/// <summary>The stored form of an event: every column, including the chain linkage.</summary>
public sealed record AuditRecord
{
    /// <summary>Gets the chain this row belongs to (1 today: one global chain).</summary>
    public int ChainId { get; init; }

    /// <summary>Gets the position in the chain, contiguous per chain.</summary>
    public long Sequence { get; init; }

    /// <summary>Gets the event's unique id.</summary>
    public Guid EventId { get; init; }

    /// <summary>Gets when it happened (UTC, 100 ns precision).</summary>
    public DateTime OccurredAtUtc { get; init; }

    /// <summary>Gets the category.</summary>
    public string Category { get; init; } = string.Empty;

    /// <summary>Gets the event type.</summary>
    public string EventType { get; init; } = string.Empty;

    /// <summary>Gets the outcome name.</summary>
    public string Outcome { get; init; } = string.Empty;

    /// <summary>Gets the reason code.</summary>
    public string? ReasonCode { get; init; }

    /// <summary>Gets the correlation id.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Gets the trace id.</summary>
    public string? TraceId { get; init; }

    /// <summary>Gets the tenant.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Gets the project.</summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Gets the run id (no foreign key).</summary>
    public Guid? RunId { get; init; }

    /// <summary>Gets the workflow id.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Gets the workflow version id.</summary>
    public Guid? WorkflowVersionId { get; init; }

    /// <summary>Gets the node id.</summary>
    public string? NodeId { get; init; }

    /// <summary>Gets the principal type name.</summary>
    public string PrincipalType { get; init; } = string.Empty;

    /// <summary>Gets the service account id.</summary>
    public Guid? ServiceAccountId { get; init; }

    /// <summary>Gets the client id.</summary>
    public string? ClientId { get; init; }

    /// <summary>Gets the user id.</summary>
    public Guid? UserId { get; init; }

    /// <summary>Gets the persona(s) at the time.</summary>
    public string? PersonaAtTime { get; init; }

    /// <summary>Gets the token id.</summary>
    public string? TokenId { get; init; }

    /// <summary>Gets the token issuer.</summary>
    public string? TokenIssuer { get; init; }

    /// <summary>Gets the token audience.</summary>
    public string? TokenAudience { get; init; }

    /// <summary>Gets the remote address.</summary>
    public string? CallerIp { get; init; }

    /// <summary>Gets the forwarded client address (trusted proxy only).</summary>
    public string? ForwardedFor { get; init; }

    /// <summary>Gets the reported (unverified) caller host.</summary>
    public string? CallerHostReported { get; init; }

    /// <summary>Gets the user agent.</summary>
    public string? UserAgent { get; init; }

    /// <summary>Gets the answering machine.</summary>
    public string? CalledMachine { get; init; }

    /// <summary>Gets the answering process id.</summary>
    public int? CalledProcessId { get; init; }

    /// <summary>Gets the answering service.</summary>
    public string? CalledService { get; init; }

    /// <summary>Gets the answering service version.</summary>
    public string? CalledServiceVersion { get; init; }

    /// <summary>Gets the called endpoint.</summary>
    public string? CalledEndpoint { get; init; }

    /// <summary>Gets the target system.</summary>
    public string? TargetSystem { get; init; }

    /// <summary>Gets the target type.</summary>
    public string? TargetType { get; init; }

    /// <summary>Gets the scope name.</summary>
    public string? ScopeName { get; init; }

    /// <summary>Gets the role.</summary>
    public string? Role { get; init; }

    /// <summary>Gets the lease id.</summary>
    public Guid? LeaseId { get; init; }

    /// <summary>Gets the requested TTL.</summary>
    public int? RequestedTtlSeconds { get; init; }

    /// <summary>Gets the granted TTL.</summary>
    public int? GrantedTtlSeconds { get; init; }

    /// <summary>Gets the vault provider name.</summary>
    public string? VaultProvider { get; init; }

    /// <summary>Gets the duration.</summary>
    public int? DurationMs { get; init; }

    /// <summary>Gets the canonical attributes JSON.</summary>
    public string AttributesJson { get; init; } = "{}";

    /// <summary>Gets the previous row's hash (32 zero bytes at the start of a chain).</summary>
    public byte[] PrevHash { get; init; } = new byte[32];

    /// <summary>Gets this row's hash.</summary>
    public byte[] Hash { get; init; } = new byte[32];
}

/// <summary>The audit write could not be completed; the caller decides what that means for its own decision.</summary>
public sealed class AuditWriteException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">Why the write failed.</param>
    /// <param name="message">A message that names no value (event type and attribute NAMES only).</param>
    /// <param name="inner">The underlying failure, if any.</param>
    public AuditWriteException(AuditWriteFailure reason, string message, Exception? inner = null)
        : base(message, inner)
    {
        Reason = reason;
    }

    /// <summary>Gets why the write failed.</summary>
    public AuditWriteFailure Reason { get; }
}

/// <summary>Why an audit write failed.</summary>
public enum AuditWriteFailure
{
    /// <summary>The event was refused by the catalog or the secret guard (a programming error, never retried).</summary>
    Refused = 0,

    /// <summary>The store could not be reached or the write failed (retryable).</summary>
    StoreFailure = 1,

    /// <summary>The chain lock could not be taken in time (retryable).</summary>
    Timeout = 2,
}
