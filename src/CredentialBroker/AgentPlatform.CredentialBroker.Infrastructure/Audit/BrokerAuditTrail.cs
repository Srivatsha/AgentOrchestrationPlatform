// File: BrokerAuditTrail.cs
// The Credential Broker's use of the shared platform audit (build-connector-credentials part 1b): the Broker's event types (registered here, in the
// Broker's own composition) and IBrokerAuditTrail over IAuditWriter.
//
// Event types (category "credentials"):
//   broker.lease.granted         a lease was issued             Outcome Granted   (Lease id, requested and granted TTL, vault provider name)
//   broker.lease.denied          a lease request was denied     Outcome Denied    ReasonCode = the CredentialDenyReason name
//   broker.lease.failed          issuance failed after policy   Outcome Error     ReasonCode BackendFailed, RecordWriteFailed or AuditWriteFailed
//   broker.lease.revoked         a lease was revoked            Outcome Granted   (Error with BackendRevokeFailed; Granted with AlreadyRevoked for a repeat)
//   broker.lease.revoke-denied   a revoke was refused           Outcome Denied    LeaseNotFound or LeaseNotOwned (the HTTP answer is the same 404 for both)
//   broker.lease.reaped          the reaper closed an expired lease   Outcome Granted   attributed to the system principal (system:<service>)
//   broker.probe.granted         a run-less probe lease was issued for a claimed connection test   Outcome Granted   (attribute connectionTestId; RunId NULL). REQUIRED write.
//   broker.probe.denied          a probe lease request was denied   Outcome Denied   ReasonCode = ProbeNotAvailable (unknown, foreign, unclaimed or finished test: one reason), ProbeLeaseOutstanding, ProbeCapExceeded, IntakeCapExceeded (email intake cycles, EI-R06), QueryTestCapExceeded (relational query tests, SE-B03; purpose attribute QueryTest), LinkLoginCheckCapExceeded (project link login checks; purpose attribute LinkLoginCheck), QuotaExceeded
//   broker.probe.failed          probe issuance failed after policy   Outcome Error   BackendFailed, RecordWriteFailed or AuditWriteFailed
//   broker.auth.failed           a request failed authentication or authorization   Outcome Denied   ReasonCode = BrokerAuthFailureReason name
//   credentials.login.vault-checked   a queued presence check was closed (build-project-connections R3-B3)   Outcome Granted (Present, Absent or Unknown) or Error (the row failed re-validation, ReasonCode Invalid)   attributes checkId and result; the pair is in the TargetType and ScopeName columns; NEVER the vault entry name, path or any value. Best effort.
//
// Project connection links (build-project-connections D4, D9 SE-P12): a run lease or intake cycle lease for a connection is decided by the project's link. The lease and probe events then carry the
// linkId and linkRevisionId attributes (also on a denial or failure once a link was found); a GRANT's Scope columns hold the ISSUED pair (the link's frozen pair) and the attributes
// requestedTargetType and requestedScopeName hold the pair the caller asked for. ReasonCode adds ProjectNotLinked, OperationNotAllowed and LinkLoginInvalid. Never a username, password, vault path or key id.
//
// Write modes. A grant is written REQUIRED: a failure propagates so the Broker revokes the backend lease and issues nothing. Everything else is best effort:
// a failed write is logged at Error (event type and exception type only; the audit writer has already counted it) and swallowed, so a denial is always
// returned. Authentication failures go through the coalescing writer (one row per source group (IPv6 by /64) and reason per window, plus a summary row with the
// suppressed count), so an unauthenticated flood cannot fill the table; the request only enqueues on a bounded background queue (CC-F04).
//
// What never enters a row: the credential value, the vault path, the token. The vault is named by PROVIDER only. A scope name or target type that is
// secret-shaped (the caller chose it) is replaced by a fixed marker so the denial of that very request can still be recorded.

namespace AgentPlatform.CredentialBroker.Infrastructure.Audit;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.CredentialBroker.Application.Interfaces;

using Microsoft.Extensions.Logging;

/// <summary>The Broker's event types.</summary>
public sealed class BrokerAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of every Broker event.</summary>
    public const string Category = "credentials";

    /// <summary>A lease was issued.</summary>
    public const string LeaseGranted = "broker.lease.granted";

    /// <summary>A lease request was denied.</summary>
    public const string LeaseDenied = "broker.lease.denied";

    /// <summary>Issuance failed after the policy allowed it.</summary>
    public const string LeaseFailed = "broker.lease.failed";

    /// <summary>A lease was revoked.</summary>
    public const string LeaseRevoked = "broker.lease.revoked";

    /// <summary>A revoke was refused.</summary>
    public const string RevokeDenied = "broker.lease.revoke-denied";

    /// <summary>The reaper revoked an expired lease.</summary>
    public const string LeaseReaped = "broker.lease.reaped";

    /// <summary>A request failed authentication or authorization.</summary>
    public const string AuthFailed = "broker.auth.failed";

    /// <summary>A queued presence check was closed (build-project-connections R3-B3): attributes checkId and result; the pair is in the typed columns; never the entry name or path.</summary>
    public const string VaultChecked = "credentials.login.vault-checked";

    /// <summary>A probe lease was issued for a connection test.</summary>
    public const string ProbeGranted = "broker.probe.granted";

    /// <summary>A probe lease request was denied.</summary>
    public const string ProbeDenied = "broker.probe.denied";

    /// <summary>Probe issuance failed after the policy allowed it.</summary>
    public const string ProbeFailed = "broker.probe.failed";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(LeaseGranted, Category, AuditAttributeSpec.Identifier("connectionId", loggable: true), AuditAttributeSpec.Text("hostPolicy", 30, loggable: true), AuditAttributeSpec.Identifier("linkId", loggable: true), AuditAttributeSpec.Identifier("linkRevisionId", loggable: true), AuditAttributeSpec.Text("requestedTargetType", 50), AuditAttributeSpec.Text("requestedScopeName", 100)),
        AuditEventTypeDefinition.Of(LeaseDenied, Category, AuditAttributeSpec.Identifier("connectionId", loggable: true), AuditAttributeSpec.Text("hostPolicy", 30, loggable: true), AuditAttributeSpec.Identifier("linkId", loggable: true), AuditAttributeSpec.Identifier("linkRevisionId", loggable: true)),
        AuditEventTypeDefinition.Of(LeaseFailed, Category, AuditAttributeSpec.Identifier("connectionId", loggable: true), AuditAttributeSpec.Identifier("linkId", loggable: true), AuditAttributeSpec.Identifier("linkRevisionId", loggable: true)),
        AuditEventTypeDefinition.Of(LeaseRevoked, Category, AuditAttributeSpec.Identifier("connectionTestId"), AuditAttributeSpec.Identifier("relationalJobId"), AuditAttributeSpec.Identifier("intakeCycleId"), AuditAttributeSpec.Identifier("mailboxJobId")),
        AuditEventTypeDefinition.Of(RevokeDenied, Category, AuditAttributeSpec.Identifier("connectionTestId"), AuditAttributeSpec.Identifier("relationalJobId"), AuditAttributeSpec.Identifier("intakeCycleId"), AuditAttributeSpec.Identifier("mailboxJobId")),
        AuditEventTypeDefinition.Of(LeaseReaped, Category, AuditAttributeSpec.Identifier("connectionTestId"), AuditAttributeSpec.Identifier("relationalJobId"), AuditAttributeSpec.Identifier("intakeCycleId"), AuditAttributeSpec.Identifier("mailboxJobId")),
        AuditEventTypeDefinition.Of(ProbeGranted, Category, AuditAttributeSpec.Identifier("connectionTestId", loggable: true), AuditAttributeSpec.Identifier("relationalJobId", loggable: true), AuditAttributeSpec.Identifier("intakeCycleId", loggable: true), AuditAttributeSpec.Identifier("mailboxJobId", loggable: true), AuditAttributeSpec.Text("revisionState", 10, loggable: true), AuditAttributeSpec.Text("hostPolicy", 30, loggable: true), AuditAttributeSpec.Flag("submitted", loggable: true), AuditAttributeSpec.Identifier("linkId", loggable: true), AuditAttributeSpec.Identifier("linkRevisionId", loggable: true), AuditAttributeSpec.Text("requestedTargetType", 50), AuditAttributeSpec.Text("requestedScopeName", 100), AuditAttributeSpec.Text("purpose", 20, loggable: true)),
        AuditEventTypeDefinition.Of(ProbeDenied, Category, AuditAttributeSpec.Identifier("connectionTestId", loggable: true), AuditAttributeSpec.Identifier("relationalJobId", loggable: true), AuditAttributeSpec.Identifier("intakeCycleId", loggable: true), AuditAttributeSpec.Identifier("mailboxJobId", loggable: true), AuditAttributeSpec.Text("revisionState", 10, loggable: true), AuditAttributeSpec.Text("hostPolicy", 30, loggable: true), AuditAttributeSpec.Identifier("linkId", loggable: true), AuditAttributeSpec.Identifier("linkRevisionId", loggable: true), AuditAttributeSpec.Text("purpose", 20, loggable: true)),
        AuditEventTypeDefinition.Of(ProbeFailed, Category, AuditAttributeSpec.Identifier("connectionTestId", loggable: true), AuditAttributeSpec.Identifier("relationalJobId", loggable: true), AuditAttributeSpec.Identifier("linkId", loggable: true), AuditAttributeSpec.Identifier("linkRevisionId", loggable: true)),
        AuditEventTypeDefinition.Of(VaultChecked, Category, AuditAttributeSpec.Identifier("checkId", loggable: true), AuditAttributeSpec.Text("result", 10, loggable: true)),
        AuditEventTypeDefinition.Of(
            AuthFailed,
            Category,
            AuditAttributeSpec.Text("method", 10, loggable: true),
            AuditAttributeSpec.Text("path", 100, loggable: true),
            AuditAttributeSpec.Integer("suppressedCount", loggable: true)),
    };
}

/// <summary>The Broker's audit settings.</summary>
/// <param name="VaultProvider">The provider NAME recorded with a grant (HashiCorp, AzureKeyVault, CyberArkConjur, Development or InMemory); never a path.</param>
public sealed record BrokerAuditOptions(string VaultProvider);

/// <summary>Implements <see cref="IBrokerAuditTrail"/> over the shared audit writer.</summary>
public sealed class BrokerAuditTrail : IBrokerAuditTrail
{
    private const string WithheldMarker = "[withheld: secret-shaped]";

    private readonly IAuditWriter _writer;
    private readonly IAuthFailureAuditQueue _authFailures;
    private readonly IAuditCallerContextAccessor _context;
    private readonly AuditEventTypeCatalog _catalog;
    private readonly BrokerAuditOptions _options;
    private readonly ILogger<BrokerAuditTrail> _logger;

    /// <summary>Creates the trail.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="authFailures">The bounded background queue that carries authentication failures to the coalescing writer (never blocks the request).</param>
    /// <param name="context">The ambient caller context (the request's, or the system's in the reaper).</param>
    /// <param name="catalog">The catalog, whose secret guard screens caller-chosen text.</param>
    /// <param name="options">The vault provider name.</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public BrokerAuditTrail(IAuditWriter writer, IAuthFailureAuditQueue authFailures, IAuditCallerContextAccessor context, AuditEventTypeCatalog catalog, BrokerAuditOptions options, ILogger<BrokerAuditTrail> logger)
    {
        _writer = writer;
        _authFailures = authFailures;
        _context = context;
        _catalog = catalog;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the entry to its event type and outcome and copy the facts into the typed columns (TTLs in whole seconds; the vault by provider name on a grant).
    /// 2. Capture the ambient caller context now.
    /// 3. Append. Required: let AuditWriteException propagate. Not required: log at Error and return.
    /// </remarks>
    public async Task RecordAsync(BrokerAuditEntry entry, bool required, CancellationToken cancellationToken = default)
    {
        var (type, outcome) = Map(entry);
        var auditEvent = new AuditEvent
        {
            Category = BrokerAuditEventTypes.Category,
            EventType = type,
            Outcome = outcome,
            ReasonCode = entry.ReasonCode,
            TenantId = entry.TenantId?.Value,
            RunId = entry.RunId?.Value,
            TargetType = Screen(entry.Scope?.TargetType),
            ScopeName = Screen(entry.Scope?.ScopeName),
            TargetSystem = Screen(entry.Scope?.TargetType),
            LeaseId = entry.LeaseId,
            RequestedTtlSeconds = Seconds(entry.RequestedTtl),
            GrantedTtlSeconds = Seconds(entry.GrantedTtl),
            VaultProvider = entry.Kind is BrokerAuditKind.LeaseGranted or BrokerAuditKind.ProbeGranted ? _options.VaultProvider : null,
            DurationMs = entry.Duration is { } d ? (int)Math.Min(int.MaxValue, d.TotalMilliseconds) : null,
            Caller = _context.Current,
            Attributes = Attributes(entry, type),
        };

        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} could not be written ({FailureType}); the decision stands.", type, ex.GetType().Name);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the broker.auth.failed event with the reason code, method and path (no query string; the writer truncates).
    /// 2. The caller context is the request's: the real remote address and, when a token validated, its claims; an unauthenticated request is Anonymous.
    /// 3. Enqueue on the bounded background queue, keyed by (source group, reason): the request thread never takes the audit chain lock for an
    ///    unauthenticated request (CC-F04). The source group is the exact IPv4 address or the /64 prefix of an IPv6 address. Never throws.
    /// </remarks>
    public Task RecordAuthFailureAsync(BrokerAuthFailureReason reason, string method, string path, CancellationToken cancellationToken = default)
    {
        try
        {
            var caller = _context.Current;
            var auditEvent = new AuditEvent
            {
                Category = BrokerAuditEventTypes.Category,
                EventType = BrokerAuditEventTypes.AuthFailed,
                Outcome = AuditOutcome.Denied,
                ReasonCode = reason.ToString(),
                Caller = caller,
                Attributes = new Dictionary<string, object?> { ["method"] = Clip(method, 10), ["path"] = Screen(Clip(path, 100)) },
            };
            _authFailures.Enqueue(auditEvent, AgentPlatform.CredentialBroker.Application.Services.SourceAddressGroup.Of(caller.CallerIp) + "|" + reason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("A broker authentication failure could not be audited ({FailureType}).", ex.GetType().Name);
        }

        return Task.CompletedTask;
    }

    /// <summary>Builds the event's attribute bag: only attributes the event type declares (the writer refuses an undeclared one).</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="type">The mapped event type.</param>
    /// <returns>The attributes.</returns>
    /// <remarks>
    /// Steps: connectionTestId for the probe and revoke events that carry one; connectionId and hostPolicy for run-lease grants and denials (build-connection-wizard W9);
    /// revisionState and hostPolicy for probe grants and denials (W8). Values are ids and fixed codes, never a host, URL or secret.
    /// </remarks>
    private Dictionary<string, object?> Attributes(BrokerAuditEntry entry, string type)
    {
        var attributes = new Dictionary<string, object?>();
        if (entry.LinkId is { } linkId)
        {
            attributes["linkId"] = linkId;
        }

        if (entry.LinkRevisionId is { } linkRevisionId)
        {
            attributes["linkRevisionId"] = linkRevisionId;
        }

        // SE-P12: when a project link chose the pair, the entry's Scope is the ISSUED pair and the pair the caller asked for is its own attribute pair (granted run and intake leases only).
        if (type is BrokerAuditEventTypes.LeaseGranted or BrokerAuditEventTypes.ProbeGranted && entry.RequestedScope is { } requested)
        {
            attributes["requestedTargetType"] = Screen(requested.TargetType);
            attributes["requestedScopeName"] = Screen(requested.ScopeName);
        }

        if (entry.ConnectionTestId is { } testId)
        {
            attributes["connectionTestId"] = testId;
        }

        if (entry.RelationalJobId is { } relationalJobId)
        {
            attributes["relationalJobId"] = relationalJobId;
        }

        if (entry.IntakeCycleId is { } intakeCycleId)
        {
            attributes["intakeCycleId"] = intakeCycleId;
        }

        if (entry.MailboxJobId is { } mailboxJobId)
        {
            attributes["mailboxJobId"] = mailboxJobId;
        }

        if (type is BrokerAuditEventTypes.LeaseGranted or BrokerAuditEventTypes.LeaseDenied or BrokerAuditEventTypes.LeaseFailed && entry.ConnectionId is { } connectionId)
        {
            attributes["connectionId"] = connectionId;
        }

        if (type is BrokerAuditEventTypes.LeaseGranted or BrokerAuditEventTypes.LeaseDenied or BrokerAuditEventTypes.ProbeGranted or BrokerAuditEventTypes.ProbeDenied && entry.HostPolicy is { } hostPolicy)
        {
            attributes["hostPolicy"] = hostPolicy;
        }

        if (type is BrokerAuditEventTypes.ProbeGranted or BrokerAuditEventTypes.ProbeDenied && entry.RevisionState is { } revisionState)
        {
            attributes["revisionState"] = revisionState;
        }

        if (type is BrokerAuditEventTypes.VaultChecked)
        {
            if (entry.PresenceCheckId is { } checkId)
            {
                attributes["checkId"] = checkId;
            }

            if (entry.PresenceResult is { } presenceResult)
            {
                attributes["result"] = presenceResult;
            }
        }

        if (type is BrokerAuditEventTypes.ProbeGranted or BrokerAuditEventTypes.ProbeDenied && entry.Purpose is { } purpose)
        {
            attributes["purpose"] = purpose;
        }

        if (type is BrokerAuditEventTypes.ProbeGranted && entry.Submitted is { } submitted)
        {
            attributes["submitted"] = submitted;
        }

        return attributes;
    }

    /// <summary>Maps a Broker audit kind to its platform event type and outcome (a revoke that failed at the backend is Error).</summary>
    private static (string Type, AuditOutcome Outcome) Map(BrokerAuditEntry entry) => entry.Kind switch
    {
        BrokerAuditKind.LeaseGranted => (BrokerAuditEventTypes.LeaseGranted, AuditOutcome.Granted),
        BrokerAuditKind.LeaseDenied => (BrokerAuditEventTypes.LeaseDenied, AuditOutcome.Denied),
        BrokerAuditKind.LeaseFailed => (BrokerAuditEventTypes.LeaseFailed, AuditOutcome.Error),
        BrokerAuditKind.LeaseRevoked => (BrokerAuditEventTypes.LeaseRevoked, entry.ReasonCode == "BackendRevokeFailed" ? AuditOutcome.Error : AuditOutcome.Granted),
        BrokerAuditKind.RevokeDenied => (BrokerAuditEventTypes.RevokeDenied, AuditOutcome.Denied),
        BrokerAuditKind.ProbeGranted => (BrokerAuditEventTypes.ProbeGranted, AuditOutcome.Granted),
        BrokerAuditKind.ProbeDenied => (BrokerAuditEventTypes.ProbeDenied, AuditOutcome.Denied),
        BrokerAuditKind.ProbeFailed => (BrokerAuditEventTypes.ProbeFailed, AuditOutcome.Error),
        BrokerAuditKind.VaultChecked => (BrokerAuditEventTypes.VaultChecked, entry.ReasonCode is null ? AuditOutcome.Granted : AuditOutcome.Error),
        _ => (BrokerAuditEventTypes.LeaseReaped, AuditOutcome.Granted),
    };

    /// <summary>Rounds a time span to whole seconds (never negative), or null when there is none.</summary>
    private static int? Seconds(TimeSpan? value) => value is { } v ? (int)Math.Clamp(Math.Round(v.TotalSeconds), 0, int.MaxValue) : null;

    /// <summary>Cuts text to at most the given number of characters.</summary>
    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Replaces caller-chosen text that looks like a secret with a fixed marker, so the request can still be audited.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The text, the marker, or null.</returns>
    private string? Screen(string? value) => value is not null && _catalog.Guard.FindMatch(value) is not null ? WithheldMarker : value;
}
