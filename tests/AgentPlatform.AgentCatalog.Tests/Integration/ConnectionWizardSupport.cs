// File: ConnectionWizardSupport.cs
// Arrange helpers for the connection wizard SERVICE tests (build-connection-wizard part A2): the real wizard, approval, import, draft tool and legacy services over the real SQL stores
// of the test database, a caller per test (tenant, user, permission codes held) and a recording stand-in for the platform audit seam (the REAL audit adapter is exercised end to end
// by the Gateway tests over HTTP). Every test makes its own tenant and users, so the suite re-runs without cleanup.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Records every wizard audit event; can be told to fail REQUIRED writes.</summary>
internal sealed class RecordingWizardAudit : IConnectionWizardAudit
{
    /// <summary>Every event written, in order.</summary>
    public List<WizardAuditEvent> Events { get; } = new();

    /// <summary>True makes every required write throw (the audit store is "down").</summary>
    public bool FailRequired { get; set; }

    /// <summary>The users of the actors built over this recorder (one recorder per test world), so a later actor can be a person nobody else of the world is.</summary>
    public HashSet<Guid> UsedUsers { get; } = new();

    /// <inheritdoc/>
    public Task RecordAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        if (required && FailRequired)
        {
            throw new InvalidOperationException("audit down");
        }

        Events.Add(auditEvent);
        return Task.CompletedTask;
    }
}

/// <summary>Records every connection test audit event.</summary>
internal sealed class RecordingTestAudit : IConnectorTestAudit
{
    /// <summary>Every event written, in order.</summary>
    public List<ConnectorTestAuditEvent> Events { get; } = new();

    /// <inheritdoc/>
    public Task RecordAsync(ConnectorTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        Events.Add(auditEvent);
        return Task.CompletedTask;
    }
}

/// <summary>One caller with the wizard services.</summary>
internal sealed record WizardActor(
    Guid TenantId, Guid UserId, IConnectionWizardService Wizard, IConnectionApprovalService Approvals, ISpecImportService Imports, IConnectionService Connections,
    IConnectorDefinitionService Definitions, IConnectionDraftToolService Tools, Actor ToolActor, RecordingWizardAudit Audit, RecordingTestAudit TestAudit);

/// <summary>Builders for the wizard service tests.</summary>
internal static class ConnectionWizardSupport
{
    /// <summary>A maker: can author connections and tools but not publish.</summary>
    public static readonly string[] MakerCodes = { "agents.view", "connectors.manage", "tools.manage" };

    /// <summary>A checker: can also publish connectors and tools.</summary>
    public static readonly string[] CheckerCodes = { "agents.view", "connectors.manage", "connectors.publish", "tools.manage", "tools.publish" };

    /// <summary>The host policy used by the credential line tests; null means "not composed".</summary>
    public static ICredentialHostPolicy? HostPolicy { get; set; }

    /// <summary>The "login replaced" marker reader used by the SE-L01 view tests; null means "not composed". Tests that set it answer a marker for ONE unique scope only.</summary>
    public static ICredentialLoginMarkerReader? Markers { get; set; }

    /// <summary>The project link store used by the SE-P07 and SE-P16 submission view tests (build-project-connections); null means "not composed".</summary>
    public static AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectConnectionLinkStore? Links { get; set; }

    /// <summary>The project link service used by the tests of the first link requested with a connection (build-simple-approvals); null means "not composed" and a submission that carries a link is refused.</summary>
    public static AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectConnectionLinkService? LinkService { get; set; }

    /// <summary>Builds the real services for a caller.</summary>
    /// <param name="tenantId">Tenant.</param>
    /// <param name="userId">User.</param>
    /// <param name="codes">Permission codes held.</param>
    /// <param name="audit">The audit stand-in to share between actors, or null for a fresh one.</param>
    /// <returns>The actor.</returns>
    public static WizardActor ActAsWizard(Guid tenantId, Guid userId, IEnumerable<string> codes, RecordingWizardAudit? audit = null)
    {
        var codeList = codes.ToArray();
        audit ??= new RecordingWizardAudit();
        lock (audit.UsedUsers)
        {
            audit.UsedUsers.Add(userId);
        }

        var guard = GuardFor(tenantId, userId, codeList);
        var connectionStore = new SqlConnectionStore(ConnectionString);
        var definitionStore = new SqlConnectorDefinitionStore(ConnectionString);
        var engines = new SqlRegisteredEngineSource(ConnectionString);
        var validator = new ConnectorManifestValidator();
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration() });
        // build-simple-approvals: the real approval policy over the test database's tenant setting (seeded ON).
        var approvals = CatalogTestSupport.ApprovalPolicyFor();
        var definitions = new ConnectorDefinitionService(definitionStore, engines, validator, new ConnectorImporter(), guard, NullLogger<ConnectorDefinitionService>.Instance, null, approvals);
        var testAudit = new RecordingTestAudit();
        var connections = new ConnectionService(connectionStore, Policy, guard, NullLogger<ConnectionService>.Instance, testAudit, HostPolicy, audit, Markers, approvals);
        var toolActor = ActAs(tenantId, userId, codeList);
        return new WizardActor(
            tenantId, userId,
            new ConnectionWizardService(new SqlConnectionWizardStore(ConnectionString), connectionStore, engines, validator, types, Policy, guard, NullLogger<ConnectionWizardService>.Instance),
            new ConnectionApprovalService(new SqlConnectionApprovalStore(ConnectionString), connectionStore, engines, validator, Policy, guard, NullLogger<ConnectionApprovalService>.Instance, audit, HostPolicy, null, Markers, Links, LinkService, approvals),
            new SpecImportService(new SqlSpecImportStore(ConnectionString), connectionStore, definitions, Policy, guard, NullLogger<SpecImportService>.Instance, audit),
            connections, definitions,
            new ConnectionDraftToolService(connectionStore, definitionStore, toolActor.Tools, guard, NullLogger<ConnectionDraftToolService>.Instance, audit),
            toolActor, audit, testAudit);
    }

    /// <summary>A fixed tenant (Test Main by default) with a maker and a checker (fixed users) sharing one audit recorder.</summary>
    /// <param name="inTenant">The fixed tenant to use: null for Test Main, <see cref="FixedTestData.AcmeCorp"/> for a foreign tenant that only probes, or <see cref="FixedTestData.TestSettings"/> when the caller holds its lock and the tenant keeps durable rows.</param>
    /// <returns>The tenant id, the maker and the checker.</returns>
    public static async Task<(Guid TenantId, WizardActor Maker, WizardActor Checker)> NewTenantAsync(Guid? inTenant = null)
    {
        var tenant = await TenantAsync(inTenant);
        var audit = new RecordingWizardAudit();
        return (tenant, ActAsWizard(tenant, UserFor(tenant, 0), MakerCodes, audit), ActAsWizard(tenant, UserFor(tenant, 1), CheckerCodes, audit));
    }

    /// <summary>Another person in the same tenant with the codes, sharing the audit recorder of <paramref name="like"/>: a fixed user no other actor of the world is.</summary>
    /// <param name="like">An existing actor of the tenant.</param>
    /// <param name="codes">The codes.</param>
    /// <returns>A new actor.</returns>
    /// <remarks>Steps: 1. Take the first of the 25 fixed users that no actor over this recorder uses (identities only; the actor holds its codes directly). 2. Build the actor over it.</remarks>
    public static Task<WizardActor> AnotherAsync(WizardActor like, IEnumerable<string> codes)
    {
        Guid userId;
        lock (like.Audit.UsedUsers)
        {
            userId = UserPool(like.TenantId).First(u => !like.Audit.UsedUsers.Contains(u));
        }

        return Task.FromResult(ActAsWizard(like.TenantId, userId, codes, like.Audit));
    }

    /// <summary>One read-only operation for the wizard.</summary>
    /// <param name="key">Operation key.</param>
    /// <param name="path">Path template.</param>
    /// <param name="method">GET or HEAD.</param>
    /// <returns>The operation.</returns>
    public static WizardOperation Operation(string key = "list_vendors", string path = "/vendors", string method = "GET") =>
        new(key, "Operation " + key, "Vendors", "Reads " + key + ".", method, path, string.Empty,
            path.Contains("{id}", StringComparison.Ordinal) ? new[] { new WizardParameter("id", "path", "string", true) } : null);

    /// <summary>A save request for a new REST connection under the allowed host.</summary>
    /// <param name="name">The connection name (unique per call by default).</param>
    /// <param name="connectionId">The connection to update, or null to create.</param>
    /// <param name="scope">The credential scope, or null.</param>
    /// <param name="operations">The operations; defaults to one.</param>
    /// <param name="baseUrl">The base URL.</param>
    /// <returns>The request.</returns>
    public static WizardSaveRequest Save(string? name = null, Guid? connectionId = null, string? scope = null, IReadOnlyList<WizardOperation>? operations = null, string? baseUrl = null) =>
        new(connectionId, RestConnectionTypeRegistration.TypeKey, name ?? FixedTestData.UniqueName("wiz"), "Test connection", baseUrl ?? "https://" + AllowedHost + "/v1",
            scope is null ? null : "HttpApi", scope, null, null, null, operations ?? new[] { Operation() }, null);

    /// <summary>The ids of the definition rows the wizard created for a tenant and a connection name, by plain SQL (a test oracle).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="displayName">The connection and definition display name.</param>
    /// <returns>The number of definitions with that display name.</returns>
    public static Task<long> DefinitionCountAsync(Guid tenantId, string displayName) =>
        ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T AND DisplayName = @N;", ("@T", tenantId), ("@N", displayName));

    /// <summary>A text value by plain SQL.</summary>
    /// <param name="sql">A single-value query.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>The text, or null.</returns>
    public static async Task<string?> TextAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToString(result);
    }

    /// <summary>Echoes the hashes of a submission view back, as the approver's client does.</summary>
    /// <param name="view">The view the approver loaded.</param>
    /// <returns>The echo.</returns>
    public static ApprovalEcho EchoOf(SubmissionView view) => new(view.ManifestSha256, view.RevisionSha256);

    /// <summary>Parses the operations of a manifest into key to method and path.</summary>
    /// <param name="manifestJson">The manifest.</param>
    /// <returns>The operations.</returns>
    public static Dictionary<string, string> OperationsOf(string manifestJson)
    {
        using var document = JsonDocument.Parse(manifestJson);
        return document.RootElement.GetProperty("operations").EnumerateArray()
            .ToDictionary(o => o.GetProperty("key").GetString()!, o => o.GetProperty("http").GetProperty("method").GetString() + " " + o.GetProperty("http").GetProperty("path").GetString());
    }
}
