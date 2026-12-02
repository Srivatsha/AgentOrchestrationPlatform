// File: ConnectionWizardAudit.cs
// The Platform API's use of the shared platform audit for the connection wizard's part A1 (build-connection-wizard; threat model connection-wizard.md sections 5.1.3, 5.3 and 7):
//   * the event types (registered here, in the host's own composition):
//       credentials.allowed-host.added / .approved / .removed   category credentials; typed TenantId, TargetType, ScopeName, Outcome, ReasonCode; attributes entryId, host (the NORMALISED
//                                                                pattern), port, wildcard. Granted for an applied change, Denied for a refusal (FORBIDDEN, MAKER_CHECKER, STALE and every
//                                                                validation code), Error for a change that failed after its Granted record.
//       connectors.discovery.requested                           category connectors (part A2); attributes kind (SampleRequest or ImportByUrl), connectionId, jobId, host (HOST AND PORT ONLY, never path or query).
//       connectors.connection.submitted / .approved / .submission-withdrawn   category connectors (part A2); attributes submissionId, connectionId, revisionId, definitionVersionId,
//                                                                manifestSha256 and revisionSha256 (digests). Approved is Denied with MAKER_CHECKER, SUBMISSION_STALE, FORBIDDEN, CONNECTION_INVALID, OPERATION_KEY_REUSED,
//                                                                WRITABLE_LOGIN_NOT_ALLOWED, ... A Granted Approved record also carries (build-project-connections-b SE-B09) queriesAdded, queriesRemoved and itemsAdded
//                                                                (counts) and queryKeysAdded / queryKeysRemoved (comma separated operation keys: keys are not secrets; never SQL text).
//       connectors.connection.tools-generated                    category connectors (part A2); attributes connectionId, definitionVersionId, count.
//       connectors.test.requested                                category connectors; typed TenantId; attributes connectionId, revisionId, testId, kind, revisionState,
//                                                                expectedCredentialMode. Granted when a test or test request was accepted, Denied with the refusal code otherwise.
//   * IConnectorTestAudit over IAuditWriter (the allowed-host event types stay registered so old records remain readable; no code writes them since 2026-11-20). The caller context (who, from where) is the AMBIENT one of the HTTP request.
// A grant's write is REQUIRED by the callers (a failure propagates and nothing is applied); a denial's write is best effort. Caller-chosen text is never recorded raw: the host is
// the normalised one (or null when the input would not normalise), the kind is mapped to a fixed vocabulary, and anything the audit secret guard flags is replaced by a fixed
// marker so the refusal of that very request can still be recorded. No secret, token, vault path, URL path or query ever enters a record.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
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

    /// <summary>A sample request or an import by URL was requested, or refused.</summary>
    public const string DiscoveryRequested = "connectors.discovery.requested";

    /// <summary>A query test was requested, or refused (build-project-connections-b SE-B09; written by QueryTestAuditAdapter).</summary>
    public const string QueryTestRequested = "connectors.query.test-requested";

    /// <summary>A query test result was read (build-project-connections-b, revision cycle 1; written by the audited-endpoint pipeline, best effort; never a row or a value).</summary>
    public const string QueryTestRead = "connectors.query.test-read";

    /// <summary>A connection was submitted for the one approval.</summary>
    public const string ConnectionSubmitted = "connectors.connection.submitted";

    /// <summary>A submission was approved, or the approval was refused.</summary>
    public const string ConnectionApproved = "connectors.connection.approved";

    /// <summary>A submission was withdrawn.</summary>
    public const string SubmissionWithdrawn = "connectors.connection.submission-withdrawn";

    /// <summary>Draft tools were generated from a connection's operations.</summary>
    public const string ToolsGenerated = "connectors.connection.tools-generated";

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
        AuditEventTypeDefinition.Of(
            DiscoveryRequested,
            ConnectorsCategory,
            AuditAttributeSpec.Text("kind", 20, loggable: true),
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("jobId", loggable: true),
            AuditAttributeSpec.Text("host", 260, loggable: true)),
        AuditEventTypeDefinition.Of(
            QueryTestRequested,
            ConnectorsCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("revisionId", loggable: true),
            AuditAttributeSpec.Identifier("jobId", loggable: true),
            AuditAttributeSpec.Digest("queryTextSha256", loggable: true),
            AuditAttributeSpec.Integer("parameterCount", loggable: true),
            AuditAttributeSpec.Integer("sampleValueCount", loggable: true)),
        AuditEventTypeDefinition.Of(
            QueryTestRead,
            ConnectorsCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("jobId", loggable: true),
            AuditAttributeSpec.Text("outcomeCode", 40, loggable: true),
            AuditAttributeSpec.Integer("rowCount", loggable: true),
            AuditAttributeSpec.Flag("expired", loggable: true)),
        SubmissionEvent(ConnectionSubmitted),
        AuditEventTypeDefinition.Of(
            ConnectionApproved,
            ConnectorsCategory,
            AuditAttributeSpec.Identifier("submissionId", loggable: true),
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("revisionId", loggable: true),
            AuditAttributeSpec.Identifier("definitionVersionId", loggable: true),
            AuditAttributeSpec.Digest("manifestSha256", loggable: true),
            AuditAttributeSpec.Digest("revisionSha256", loggable: true),
            AuditAttributeSpec.Integer("queriesAdded", loggable: true),
            AuditAttributeSpec.Integer("queriesRemoved", loggable: true),
            AuditAttributeSpec.Integer("itemsAdded", loggable: true),
            AuditAttributeSpec.Text("queryKeysAdded", 1000, loggable: true),
            AuditAttributeSpec.Text("queryKeysRemoved", 1000, loggable: true),
            AuditAttributeSpec.Flag("selfApproved", loggable: true),
            AuditAttributeSpec.Identifier("linkRevisionId", loggable: true)),
        SubmissionEvent(SubmissionWithdrawn),
        AuditEventTypeDefinition.Of(
            ToolsGenerated,
            ConnectorsCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("definitionVersionId", loggable: true),
            AuditAttributeSpec.Integer("count", loggable: true)),
    };

    /// <summary>Defines a submission event type: submission, connection, revision and definition version ids and the two content digests.</summary>
    private static AuditEventTypeDefinition SubmissionEvent(string name) => AuditEventTypeDefinition.Of(
        name,
        ConnectorsCategory,
        AuditAttributeSpec.Identifier("submissionId", loggable: true),
        AuditAttributeSpec.Identifier("connectionId", loggable: true),
        AuditAttributeSpec.Identifier("revisionId", loggable: true),
        AuditAttributeSpec.Identifier("definitionVersionId", loggable: true),
        AuditAttributeSpec.Digest("manifestSha256", loggable: true),
        AuditAttributeSpec.Digest("revisionSha256", loggable: true),
        AuditAttributeSpec.Identifier("linkRevisionId", loggable: true));

    /// <summary>Defines an allowed-host event type: entry id, host, port and the wildcard flag.</summary>
    private static AuditEventTypeDefinition HostEvent(string name) => AuditEventTypeDefinition.Of(
        name,
        CredentialsCategory,
        AuditAttributeSpec.Identifier("entryId", loggable: true),
        AuditAttributeSpec.Text("host", 253, loggable: true),
        AuditAttributeSpec.Integer("port", loggable: true),
        AuditAttributeSpec.Flag("wildcard", loggable: true));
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

/// <summary>Writes the wizard's discovery, approval and tool generation events through the shared audit writer.</summary>
public sealed class ConnectionWizardAuditAdapter : IConnectionWizardAudit
{
    private const string WithheldMarker = "[withheld: secret-shaped]";

    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly AuditEventTypeCatalog _catalog;
    private readonly ILogger<ConnectionWizardAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="catalog">The catalog, whose secret guard screens the host text.</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public ConnectionWizardAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, AuditEventTypeCatalog catalog, ILogger<ConnectionWizardAuditAdapter> logger)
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
    /// 2. Put the ids, the two digests, the kind, the host (host and port only; a host the secret guard flags becomes a fixed marker) and the count in the attributes; nothing else.
    /// 3. Append with the ambient caller context. Required: let the failure propagate. Not required: log the exception type at Error and return.
    /// </remarks>
    public async Task RecordAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        var type = auditEvent.Action switch
        {
            WizardAuditAction.DiscoveryRequested => ConnectionWizardAuditEventTypes.DiscoveryRequested,
            WizardAuditAction.Submitted => ConnectionWizardAuditEventTypes.ConnectionSubmitted,
            WizardAuditAction.Approved => ConnectionWizardAuditEventTypes.ConnectionApproved,
            WizardAuditAction.Withdrawn => ConnectionWizardAuditEventTypes.SubmissionWithdrawn,
            _ => ConnectionWizardAuditEventTypes.ToolsGenerated,
        };
        var attributes = new Dictionary<string, object?>();
        void Put(string name, object? value)
        {
            if (value is not null)
            {
                attributes[name] = value;
            }
        }

        Put("connectionId", auditEvent.ConnectionId);
        if (auditEvent.Action == WizardAuditAction.DiscoveryRequested)
        {
            Put("kind", auditEvent.Kind);
            Put("jobId", auditEvent.JobId);
            Put("host", auditEvent.Host is { } host ? (_catalog.Guard.FindMatch(host) is not null ? WithheldMarker : host) : null);
        }
        else if (auditEvent.Action == WizardAuditAction.ToolsGenerated)
        {
            Put("definitionVersionId", auditEvent.DefinitionVersionId);
            Put("count", auditEvent.Count);
        }
        else
        {
            Put("submissionId", auditEvent.SubmissionId);
            Put("revisionId", auditEvent.RevisionId);
            Put("definitionVersionId", auditEvent.DefinitionVersionId);
            Put("manifestSha256", auditEvent.ManifestSha256);
            Put("revisionSha256", auditEvent.RevisionSha256);
            // build-simple-approvals: the project link revision tied to the submission (requested with it, activated by the same approval, withdrawn with it).
            Put("linkRevisionId", auditEvent.LinkRevisionId);
            if (auditEvent.Action == WizardAuditAction.Approved)
            {
                // SE-B09: counts and keys of the queries an approval adds and removes; a key text the secret guard flags becomes the fixed marker (keys are not secrets, but the guard is the guard).
                Put("queriesAdded", auditEvent.QueriesAdded);
                Put("queriesRemoved", auditEvent.QueriesRemoved);
                Put("itemsAdded", auditEvent.ItemsAdded);
                Put("queryKeysAdded", auditEvent.QueryKeysAdded is { } added ? (_catalog.Guard.FindMatch(added) is not null ? WithheldMarker : added) : null);
                Put("queryKeysRemoved", auditEvent.QueryKeysRemoved is { } removed ? (_catalog.Guard.FindMatch(removed) is not null ? WithheldMarker : removed) : null);
                // build-simple-approvals: the self-approval marker (flag, only when true).
                Put("selfApproved", auditEvent.SelfApproved is true ? true : null);
            }
        }

        var record = new AuditEvent
        {
            Category = ConnectionWizardAuditEventTypes.ConnectorsCategory,
            EventType = type,
            Outcome = auditEvent.Outcome switch
            {
                WizardAuditOutcome.Granted => AuditOutcome.Granted,
                WizardAuditOutcome.Denied => AuditOutcome.Denied,
                _ => AuditOutcome.Error,
            },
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
            _logger.LogError("The platform audit event {EventType} could not be written ({FailureType}); the decision stands.", type, ex.GetType().Name);
        }
    }
}
