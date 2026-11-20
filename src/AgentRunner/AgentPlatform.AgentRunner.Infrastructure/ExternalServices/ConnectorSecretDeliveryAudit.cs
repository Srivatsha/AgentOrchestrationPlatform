// File: ConnectorSecretDeliveryAudit.cs
// The Runner's use of the shared platform audit (build-connector-credentials part 1b): the event type runner.connector.secret-delivered and the
// IConnectorSecretDeliveryAudit implementation over IAuditWriter. Part 2 calls it at the secret delivery point (see the port's header).
//
// The event (category "credentials"): RunId, TenantId, NodeId, TargetSystem, ScopeName, LeaseId as typed columns; Outcome Granted when the credential was
// delivered, Error with a ReasonCode when it was not; attributes connectorId and placement. NO value, no URL, no header text. The caller is the Runner's
// registered service client ("agent-runner" by ServiceAuth:ClientId) acting for the run's tenant, built explicitly with AuditCallerContextBuilder because
// the Runner is a worker with no HTTP request; the machine name rides as the REPORTED host (it is the Runner's own claim, not verified by anyone).

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>The Runner's audit event types.</summary>
public sealed class RunnerAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category.</summary>
    public const string Category = "credentials";

    /// <summary>The category of the wizard fetch event (build-connection-wizard).</summary>
    public const string ConnectorsCategory = "connectors";

    /// <summary>A connector credential was delivered to (or refused for) a connector call.</summary>
    public const string SecretDelivered = "runner.connector.secret-delivered";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            SecretDelivered,
            Category,
            AuditAttributeSpec.Text("connectorId", 100, loggable: true),
            AuditAttributeSpec.Text("placement", 20, loggable: true),
            AuditAttributeSpec.Identifier("connectionTestId", loggable: true),
            AuditAttributeSpec.Text("hostPolicy", 30, loggable: true),
            AuditAttributeSpec.Text("host", 260, loggable: true)),
        // build-connection-wizard (5.4, 7): a sample request or an import by URL finished in the Runner.
        AuditEventTypeDefinition.Of(
            ConnectorFetchAudit.EventType,
            ConnectorsCategory,
            AuditAttributeSpec.Text("kind", 20, loggable: true),
            AuditAttributeSpec.Identifier("jobId", loggable: true),
            AuditAttributeSpec.Text("host", 260, loggable: true),
            AuditAttributeSpec.Integer("bytesRead", loggable: true),
            AuditAttributeSpec.Flag("credentialUsed", loggable: true)),
    };
}

/// <summary>Writes secret-delivery events through the shared audit writer.</summary>
public sealed class ConnectorSecretDeliveryAudit : IConnectorSecretDeliveryAudit
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly AuditEventTypeCatalog _catalog;
    private readonly ILogger<ConnectorSecretDeliveryAudit> _logger;

    /// <summary>Creates the helper.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="catalog">The audit event catalog, whose secret guard screens the destination text.</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public ConnectorSecretDeliveryAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, AuditEventTypeCatalog catalog, ILogger<ConnectorSecretDeliveryAudit> logger)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _catalog = catalog;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the run's tenant, correlated by run id.
    /// 2. Map the delivery to the event (Granted when delivered, Error with the reason otherwise) with typed columns and the two attributes.
    /// 3. Append. A failure throws when required, otherwise it is logged and swallowed.
    /// </remarks>
    public async Task RecordAsync(ConnectorSecretDelivery delivery, bool required, CancellationToken cancellationToken = default)
    {
        var attributes = new Dictionary<string, object?> { ["connectorId"] = delivery.ConnectorId, ["placement"] = delivery.Placement };
        if (delivery.ConnectionTestId is { } testId)
        {
            attributes["connectionTestId"] = testId;
        }

        if (delivery.HostPolicy is { } hostPolicy)
        {
            attributes["hostPolicy"] = hostPolicy;
        }

        if (delivery.Host is { } host)
        {
            // The destination is a normalised host and port; if the audit secret guard would flag it, a fixed marker is recorded instead (the delivery is still audited).
            attributes["host"] = _catalog.Guard.FindMatch(host) is not null ? "[withheld: secret-shaped]" : host;
        }

        var auditEvent = new AuditEvent
        {
            Category = RunnerAuditEventTypes.Category,
            EventType = RunnerAuditEventTypes.SecretDelivered,
            Outcome = delivery.Delivered ? AuditOutcome.Granted : AuditOutcome.Error,
            ReasonCode = delivery.Delivered ? null : delivery.ReasonCode ?? "NotDelivered",
            TenantId = delivery.TenantId,
            RunId = delivery.RunId,
            NodeId = delivery.NodeId,
            TargetSystem = delivery.TargetSystem,
            ScopeName = delivery.ScopeName,
            LeaseId = delivery.LeaseId,
            Caller = _contexts.ForService(_clientId, delivery.TenantId, (delivery.RunId ?? delivery.ConnectionTestId)?.ToString("D")),
            Attributes = attributes,
        };

        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The secret delivery audit event could not be written ({FailureType}); the delivery proceeds.", ex.GetType().Name);
        }
    }
}
