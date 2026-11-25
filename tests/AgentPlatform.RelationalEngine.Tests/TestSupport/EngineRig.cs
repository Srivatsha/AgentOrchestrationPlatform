// File: EngineRig.cs
// Builds a complete in-memory world around the REAL RelationalToolRuntime (with the real resolver, target policy, limiter and manifest parser): a tenant,
// a published Relational definition version with its SHA-256, a connection with an Active revision, its details, and the fakes the engine reads through.
// Tests change one thing (the manifest, the environment, the provider, the pinned connection) and assert the outcome and what the fakes saw.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.Runtime;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.Tests.TestSupport;

/// <summary>The in-memory world of one runtime test.</summary>
public sealed class EngineRig
{
    /// <summary>A valid manifest: one approved query, one read-table and one describe-schema operation.</summary>
    public const string ManifestJson = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0",
         "display":{"name":"Lab ERP","description":"Purchase orders","iconKey":"database"},
         "auth":{"type":"databaseLogin"},
         "operations":[
          {"key":"get_po","displayName":"Get PO","description":"Look up one purchase order","kind":"approvedQuery",
           "sql":"SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po",
           "parameters":[{"name":"po","type":"string","required":true,"maxLength":40,"sensitive":true}],
           "columns":[{"name":"PoNumber","type":"varchar"},{"name":"Supplier","type":"nvarchar"},{"name":"Amount","type":"decimal","sensitive":true}]},
          {"key":"read_pos","displayName":"Read POs","description":"Read purchase orders","kind":"readTable",
           "object":{"schema":"dbo","name":"PurchaseOrders"},
           "columns":[{"name":"PoNumber","type":"varchar"},{"name":"Supplier","type":"nvarchar"},{"name":"Amount","type":"decimal","sensitive":true}],
           "keyColumns":["PoNumber"]},
          {"key":"describe","displayName":"Describe","description":"Describe the PO table","kind":"describeSchema",
           "objects":[{"schema":"dbo","name":"PurchaseOrders"}]}
         ]}
        """;

    /// <summary>The run's tenant.</summary>
    public Guid TenantA { get; } = Guid.NewGuid();

    /// <summary>Another tenant.</summary>
    public Guid TenantB { get; } = Guid.NewGuid();

    /// <summary>The run.</summary>
    public Guid RunId { get; } = Guid.NewGuid();

    /// <summary>The pinned tool version.</summary>
    public Guid ToolVersionId { get; } = Guid.NewGuid();

    /// <summary>The definition.</summary>
    public Guid DefinitionId { get; } = Guid.NewGuid();

    /// <summary>The definition version.</summary>
    public Guid DefinitionVersionId { get; } = Guid.NewGuid();

    /// <summary>The connection.</summary>
    public Guid ConnectionId { get; } = Guid.NewGuid();

    /// <summary>The Active revision.</summary>
    public Guid RevisionId { get; } = Guid.NewGuid();

    /// <summary>The provider fake.</summary>
    public FakeProvider Provider { get; } = new();

    /// <summary>The login source fake.</summary>
    public RecordingLoginSource Logins { get; } = new();

    /// <summary>The recorder fake.</summary>
    public CapturingRecorder Recorder { get; } = new();

    /// <summary>The details reader fake.</summary>
    public FakeDetailsReader Details { get; } = new();

    /// <summary>The validator fake.</summary>
    public FakeValidator Validator { get; } = new();

    /// <summary>The artifact sink fake.</summary>
    public CapturingSink Sink { get; } = new();

    /// <summary>The definition store fake.</summary>
    public FakeDefinitionStore Definitions { get; } = new();

    /// <summary>The connection store fake.</summary>
    public FakeConnectionStore Connections { get; } = new();

    /// <summary>The run attribution fake.</summary>
    public FakeAttribution Attribution { get; } = new();

    /// <summary>The target policy in force.</summary>
    public DatabaseTargetPolicy Policy { get; }

    /// <summary>The real runtime under test.</summary>
    public RelationalToolRuntime Runtime { get; }

    /// <summary>Builds the world.</summary>
    /// <param name="environment">The host environment name.</param>
    /// <param name="manifest">The manifest text published as the version (its hash is computed from it unless tampered).</param>
    /// <param name="configure">Changes the operator options.</param>
    /// <param name="provider">Whether the provider registered with the engine is operational.</param>
    public EngineRig(string environment = "Production", string? manifest = null, Action<RelationalEngineOptions>? configure = null, bool provider = true)
    {
        var options = new RelationalEngineOptions();
        configure?.Invoke(options);
        Provider.IsOperational = provider;
        Policy = new DatabaseTargetPolicy(options, environment);
        var text = manifest ?? ManifestJson;
        PublishVersion(text, ConnectorDefinitionService.Sha256Hex(text));
        var revision = new ConnectionRevisionRecord(RevisionId, ConnectionId, 1, "Active", string.Empty, "{}", null, null, 1000, Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow, "AAAA");
        var summary = new ConnectionSummary(ConnectionId, DefinitionId, "lab_erp", "Lab ERP", string.Empty, RevisionId, DateTime.UtcNow, false, "AAAA");
        Connections.Connections[(TenantA, ConnectionId)] = new ConnectionDetail(summary, new[] { revision });
        Details.Rows[(TenantA, ConnectionId, RevisionId)] = new ConnectionDetails("dbhost", 1433, "DemoLab", EncryptMode.Mandatory, false, true);

        var resolver = new RelationalConnectionResolver(Details, Logins, Policy);
        Runtime = new RelationalToolRuntime(
            Definitions, Connections, new RelationalProviderRegistry(new[] { Provider }), Validator, resolver, Sink, Recorder, Attribution,
            new ConnectionConcurrencyLimiter(options.EffectiveConcurrency(), TimeSpan.FromMilliseconds(200)), Options.Create(options), NullLogger<RelationalToolRuntime>.Instance);
    }

    /// <summary>Publishes (replaces) the definition version of tenant A.</summary>
    /// <param name="manifestText">The manifest text stored on the row.</param>
    /// <param name="sha256">The hash stored on the row (a wrong value simulates tampering).</param>
    /// <param name="engine">The engine on the row.</param>
    /// <param name="provider">The provider on the row.</param>
    /// <param name="status">The status on the row.</param>
    public void PublishVersion(string manifestText, string? sha256, string engine = "Relational", string provider = "SqlServer", string status = "Published") =>
        Definitions.Versions[(TenantA, DefinitionVersionId)] = new DefinitionVersionRecord(
            DefinitionVersionId, DefinitionId, "lab_erp", engine, provider, 1, status, manifestText, sha256, Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow, null, null, "AAAA", false);

    /// <summary>Builds a call as the Runner would: tenant from the run context, everything else from the pinned tool version.</summary>
    /// <param name="operationKey">The manifest operation key.</param>
    /// <param name="arguments">The model's arguments.</param>
    /// <param name="toolOperationKey">The tool's connector operation key, or null for a definition-backed HttpApi tool.</param>
    /// <param name="tenant">The run's tenant (default tenant A).</param>
    /// <param name="connection">The pinned connection (default the world's connection).</param>
    /// <returns>The call.</returns>
    public RelationalToolCall Call(string operationKey = "get_po", string arguments = "{\"po\":\"PO-1\"}", string? toolOperationKey = null, Guid? tenant = null, Guid? connection = null) =>
        new(tenant ?? TenantA, RunId, "node1", ToolVersionId, toolOperationKey, DefinitionVersionId, connection ?? ConnectionId, operationKey, null, null, null, arguments);

    /// <summary>Builds a read result of the given number of rows (each a JSON object with the declared columns).</summary>
    /// <param name="count">Row count.</param>
    /// <param name="truncated">The truncated flag.</param>
    /// <param name="truncatedBy">The truncated-by text.</param>
    /// <returns>The result.</returns>
    public static RelationalReadResult Rows(int count, bool truncated = false, string? truncatedBy = null) =>
        new(Enumerable.Range(1, count).Select(i => JsonSerializer.SerializeToElement(new { PoNumber = "PO-" + i, Supplier = "Acme", Amount = 10.5m })).ToList(), truncated, truncatedBy, count * 40L, false, null);
}
