// File: RequestAuditContracts.cs
// Seams and pure helpers for the platform-wide request audit (build-platform-audit; threat note docs/architecture/threat-models/platform-audit.md):
//   IAuditDeferredQueue      a bounded, drop-oldest, off-request-thread queue in front of the coalescing writer. Authentication and authorization
//                            failures (401 and 403) and the once-per-token session row go through it, so a request never takes the audit chain lock for an
//                            unauthenticated caller (T2). The Infrastructure implementation is AuditDeferredQueue.
//   IAuditPersonaResolver    resolves the persona names a user holds at the time of an audited action (PersonaAtTime). Implemented by the host over its
//                            identity component, so this layer stays free of any identity dependency. Optional: without one, the claim (if any) is used.
//   AuditSourceGroup         the coalescing source group of a caller address: the exact IPv4 address, or the /64 prefix of an IPv6 address.
//   AuditReasonCodes         turns a status code or a caller-supplied problem code into a fixed, bounded reason code (never free text).

using System.Net;
using System.Text;
using AgentPlatform.Audit.Domain;

namespace AgentPlatform.Audit.Application;

/// <summary>
/// Accepts audit events for coalesced writing on a background reader, without blocking the request. Two lanes (PA-F05): events of ANONYMOUS callers
/// (no validated identity and no proven tenant, see <see cref="AuditDeferredLanes.IsAnonymous"/>) share one buffer and the anonymous global cap; every
/// other event (authenticated callers, the first-seen session row, a proven webhook fire) has its own buffer and cap, which an anonymous flood cannot reach.
/// </summary>
public interface IAuditDeferredQueue
{
    /// <summary>Gets how many items were dropped because a lane was full (both lanes).</summary>
    long Dropped { get; }

    /// <summary>Queues one event (its caller context must already be captured). Never blocks and never throws.</summary>
    /// <param name="auditEvent">The event, with <see cref="AuditEvent.Caller"/> set.</param>
    /// <param name="key">The coalescing key.</param>
    void Enqueue(AuditEvent auditEvent, string key);
}

/// <summary>Chooses the deferred-queue lane of an event (PA-F05).</summary>
public static class AuditDeferredLanes
{
    /// <summary>Whether an event belongs to the anonymous lane: its caller is Anonymous (or not captured) and neither the event nor the caller has a tenant.</summary>
    /// <param name="auditEvent">The event.</param>
    /// <returns>True for the anonymous lane.</returns>
    public static bool IsAnonymous(AuditEvent auditEvent) =>
        (auditEvent.Caller?.PrincipalType ?? AuditPrincipalType.Anonymous) == AuditPrincipalType.Anonymous
        && auditEvent.TenantId is null
        && auditEvent.Caller?.TenantId is null;
}

/// <summary>Resolves the persona names a user holds at the time of an action.</summary>
public interface IAuditPersonaResolver
{
    /// <summary>Returns the user's persona names in the tenant (comma separated, ordinal order), or null when none or unknown.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The persona names, or null.</returns>
    Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
}

/// <summary>The coalescing source group of a caller address.</summary>
public static class AuditSourceGroup
{
    /// <summary>Returns the exact IPv4 address, the /64 prefix of an IPv6 address, or "unknown".</summary>
    /// <param name="address">The caller address text (may be null).</param>
    /// <returns>The group.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Unparsable or empty input is "unknown".
    /// 2. An IPv4-mapped IPv6 address is unmapped; IPv4 is returned as is.
    /// 3. IPv6 keeps its first 8 bytes (the /64 prefix) so one host cannot open a new coalescing window per address it controls.
    /// </remarks>
    public static string Of(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !IPAddress.TryParse(address, out var ip))
        {
            return "unknown";
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return ip.ToString();
        }

        var bytes = ip.GetAddressBytes();
        for (var i = 8; i < bytes.Length; i++)
        {
            bytes[i] = 0;
        }

        return new IPAddress(bytes) + "/64";
    }
}

/// <summary>Fixed, bounded reason codes derived from an HTTP answer.</summary>
public static class AuditReasonCodes
{
    /// <summary>The reason of a required audit write that failed (the action answered 503 and applied nothing).</summary>
    public const string AuditWriteFailed = "AUDIT_WRITE_FAILED";

    /// <summary>The reason of a Required endpoint that succeeded without writing its record before the effect (PA-F03: the forgotten required write made visible).</summary>
    public const string RequiredNotPrewritten = "REQUIRED_NOT_PREWRITTEN";

    /// <summary>The fixed route marker of a request that matched no endpoint (PA-F02: never the path text).</summary>
    public const string UnmatchedRoute = "[unmatched]";

    /// <summary>The reason of an action that threw an unhandled exception.</summary>
    public const string UnhandledException = "UNHANDLED_EXCEPTION";

    /// <summary>The reason of a project the caller cannot reach (answered with the same 404 as a missing one).</summary>
    public const string ProjectNotAccessible = "PROJECT_NOT_ACCESSIBLE";

    /// <summary>Maps a status code to its outcome.</summary>
    /// <param name="status">The HTTP status code.</param>
    /// <returns>Granted below 400, Denied for 4xx, Error for 5xx.</returns>
    public static AuditOutcome OutcomeOf(int status) => status < 400 ? AuditOutcome.Granted : status < 500 ? AuditOutcome.Denied : AuditOutcome.Error;

    /// <summary>Maps a status code to a generic reason code (null for success).</summary>
    /// <param name="status">The HTTP status code.</param>
    /// <returns>The reason code.</returns>
    public static string? OfStatus(int status) => status switch
    {
        < 400 => null,
        400 => "VALIDATION_FAILED",
        401 => "UNAUTHENTICATED",
        403 => "FORBIDDEN",
        404 => "NOT_FOUND",
        409 => "CONFLICT",
        410 => "GONE",
        413 => "TOO_LARGE",
        422 => "UNPROCESSABLE",
        429 => "RATE_LIMITED",
        503 => "UNAVAILABLE",
        < 500 => "HTTP_" + status,
        _ => "SERVER_ERROR",
    };

    /// <summary>Normalizes a machine-readable problem code (for example "last_project_owner") into an upper-case reason code.</summary>
    /// <param name="code">The code a component put on its problem answer.</param>
    /// <param name="guard">The secret guard; a flagged code is dropped.</param>
    /// <returns>The normalized code (letters, digits and underscores, at most 60 characters), or null when unusable.</returns>
    /// <remarks>
    /// Steps: upper-case; every character that is not a letter or digit becomes an underscore; trim underscores; cut at 60; drop it when empty or when the
    /// secret guard flags it (a reason code is a typed column and must never carry a secret).
    /// </remarks>
    public static string? Normalize(string? code, AuditSecretGuard? guard)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(code.Length, 60));
        foreach (var ch in code.Trim())
        {
            if (sb.Length >= 60)
            {
                break;
            }

            sb.Append(char.IsAsciiLetterOrDigit(ch) ? char.ToUpperInvariant(ch) : '_');
        }

        var normalized = sb.ToString().Trim('_');
        if (normalized.Length == 0 || (guard is not null && guard.FindMatch(normalized) is not null))
        {
            return null;
        }

        return normalized;
    }
}
