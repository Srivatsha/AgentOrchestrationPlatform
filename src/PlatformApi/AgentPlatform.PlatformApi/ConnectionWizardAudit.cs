// File: ConnectionWizardAudit.cs
// The Platform API's use of the shared platform audit for the connection wizard's part A1 (build-connection-wizard; threat model connection-wizard.md sections 5.1.3, 5.3 and 7):
//   * the event types (registered here, in the host's own composition):
//       credentials.allowed-host.added / .approved / .removed   category credentials; typed TenantId, TargetType, ScopeName, Outcome, ReasonCode; attributes entryId, host (the NORMALISED
//                                                                pattern), port, wildcard. Granted for an applied change, Denied for a refusal (FORBIDDEN, MAKER_CHECKER, STALE and every
//                                                                validation code), Error for a change that failed after its Granted record.
//       connectors.test.requested                                category connectors; typed TenantId; attributes connectionId, revisionId, testId, kind, revisionState,
//                                                                expectedCredentialMode. Granted when a test or test request was accepted, Denied with the refusal code otherwise.
//   * ICredentialHostAudit and IConnectorTestAudit over IAuditWriter. The caller context (who, from where) is the AMBIENT one of the HTTP request.
// A grant's write is REQUIRED by the callers (a failure propagates and nothing is applied); a denial's write is best effort. Caller-chosen text is never recorded raw: the host is
// the normalised one (or null when the input would not normalise), the kind is mapped to a fixed vocabulary, and anything the audit secret guard flags is replaced by a fixed
// marker so the refusal of that very request can still be recorded. No secret, token, vault path, URL path or query ever enters a record.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.CredentialHosts.Application;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.PlatformApi;

/// <summary>The audit event types of the connection wizard's Platform API side.</summary>
public sealed class ConnectionWizardAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of the allowed-host events.</summary>
    public const string CredentialsCategory = "credentials";

    /// <summary>The category of the test request event.</summary>
    public const string ConnectorsCategory = "connectors";

    /// <summary>An allowed-host entry was added (Pending) or the add was refused.</summary>
    public const string AllowedHostAdded = "credentials.allowed-host.added";

    /// <summary>An allowed-host entry was approved or the approval was refused.</summary>
    public const string AllowedHostApproved = "credentials.allowed-host.approved";

    /// <summary>An allowed-host entry was removed (including an expired Pending one, reason EXPIRED) or the removal was refused.</summary>
    public const string AllowedHostRemoved = "credentials.allowed-host.removed";

    /// <summary>A connection test or test request was requested, or refused.</summary>
    public const string TestRequested = "connectors.test.requested";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        HostEvent(AllowedHostAdded),
        HostEvent(AllowedHostApproved),
        HostEvent(AllowedHostRemoved),
        AuditEventTypeDefinition.Of(
            TestRequested,
            ConnectorsCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("revisionId", loggable: true),
            AuditAttributeSpec.Identifier("testId", loggable: true),
            AuditAttributeSpec.Text("kind", 20, loggable: true),
            AuditAttributeSpec.Text("revisionState", 10, loggable: true),
            AuditAttributeSpec.Text("expectedCredentialMode", 30, loggable: true)),
    };

    private static AuditEventTypeDefinition HostEvent(string name) => AuditEventTypeDefinition.Of(
        name,
        CredentialsCategory,
        AuditAttributeSpec.Identifier("entryId", loggable: true),
        AuditAttributeSpec.Text("host", 253, loggable: true),
        AuditAttributeSpec.Integer("port", loggable: true),
        AuditAttributeSpec.Flag("wildcard", loggable: true));
}

/// <summary>Writes the allowed-host list events through the shared audit writer.</summary>
public sealed class CredentialHostAuditAdapter : ICredentialHostAudit
{
    private const string WithheldMarker = "[withheld: secret-shaped]";

    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly AuditEventTypeCatalog _catalog;
    private readonly ILogger<CredentialHostAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="catalog">The catalog, whose secret guard screens caller-chosen text.</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public CredentialHostAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, AuditEventTypeCatalog catalog, ILogger<CredentialHostAuditAdapter> logger)
    {
        _writer = writer;
        _context = context;
        _catalog = catalog;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the action to its event type and the outcome to Granted, Denied or Error.
    /// 2. Copy tenant, target type, scope name and reason into the typed columns and the entry id, normalised host, port and wildcard flag into the attributes (a host or scope the secret
    ///    guard flags is replaced by a fixed marker).
    /// 3. Append with the ambient caller context. Required: let the failure propagate. Not required: log the exception type at Error and return.
    /// </remarks>
    public async Task RecordAsync(CredentialHostAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        var type = auditEvent.Action switch
        {
            CredentialHostAuditAction.Added => ConnectionWizardAuditEventTypes.AllowedHostAdded,
            CredentialHostAuditAction.Approved => ConnectionWizardAuditEventTypes.AllowedHostApproved,
            _ => ConnectionWizardAuditEventTypes.AllowedHostRemoved,
        };
        var attributes = new Dictionary<string, object?>();
        if (auditEvent.EntryId is { } entryId)
        {
            attributes["entryId"] = entryId;
        }

        if (auditEvent.Host is { } host)
        {
            attributes["host"] = Screen(host);
        }

        if (auditEvent.Port is { } port)
        {
            attributes["port"] = port;
        }

        if (auditEvent.Wildcard is { } wildcard)
        {
            attributes["wildcard"] = wildcard;
        }

        var record = new AuditEvent
        {
            Category = ConnectionWizardAuditEventTypes.CredentialsCategory,
            EventType = type,
            Outcome = auditEvent.Outcome switch
            {
                CredentialHostAuditOutcome.Granted => AuditOutcome.Granted,
                CredentialHostAuditOutcome.Denied => AuditOutcome.Denied,
                _ => AuditOutcome.Error,
            },
            ReasonCode = auditEvent.ReasonCode,
            TenantId = auditEvent.TenantId,
            TargetType = Screen(auditEvent.TargetType),
            ScopeName = Screen(auditEvent.ScopeName),
            Caller = _context.Current,
            Attributes = attributes,
        };

        try
        {
            await _writer.AppendAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} could not be written ({FailureType}); the decision stands.", type, ex.GetType().Name);
        }
    }

    /// <summary>Replaces caller-chosen text that looks like a secret with a fixed marker.</summary>
    private string Screen(string value) => _catalog.Guard.FindMatch(value) is not null ? WithheldMarker : value;
}

/// <summary>Writes the test request events through the shared audit writer.</summary>
public sealed class ConnectorTestAuditAdapter : IConnectorTestAudit
{
    private static readonly HashSet<string> KnownKinds = new(StringComparer.OrdinalIgnoreCase) { "reachability", "testrequest", "samplerequest" };

    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<ConnectorTestAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="logger">Logs a failed best-effort write (exception type only).</param>
    public ConnectorTestAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, ILogger<ConnectorTestAuditAdapter> logger)
    {
        _writer = writer;
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: map Granted to Granted and a refusal to Denied with its reason code; put ids and fixed vocabulary in the attributes (a kind outside the vocabulary becomes "invalid", so a
    /// caller's free text is never recorded); append with the ambient caller context; a required write propagates its failure, a best-effort one is logged by exception type.
    /// </remarks>
    public async Task RecordAsync(ConnectorTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        var attributes = new Dictionary<string, object?>
        {
            ["connectionId"] = auditEvent.ConnectionId,
            ["kind"] = KnownKinds.Contains(auditEvent.Kind) ? auditEvent.Kind.ToLowerInvariant() : "invalid",
        };
        if (auditEvent.RevisionId is { } revisionId)
        {
            attributes["revisionId"] = revisionId;
        }

        if (auditEvent.TestId is { } testId)
        {
            attributes["testId"] = testId;
        }

        if (auditEvent.RevisionState is { } state)
        {
            attributes["revisionState"] = state;
        }

        if (auditEvent.ExpectedCredentialMode is { } mode)
        {
            attributes["expectedCredentialMode"] = mode;
        }

        var record = new AuditEvent
        {
            Category = ConnectionWizardAuditEventTypes.ConnectorsCategory,
            EventType = ConnectionWizardAuditEventTypes.TestRequested,
            Outcome = auditEvent.Granted ? AuditOutcome.Granted : AuditOutcome.Denied,
            ReasonCode = auditEvent.ReasonCode,
            TenantId = auditEvent.TenantId,
            Caller = _context.Current,
            Attributes = attributes,
        };

        try
        {
            await _writer.AppendAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} could not be written ({FailureType}); the decision stands.", ConnectionWizardAuditEventTypes.TestRequested, ex.GetType().Name);
        }
    }
}
