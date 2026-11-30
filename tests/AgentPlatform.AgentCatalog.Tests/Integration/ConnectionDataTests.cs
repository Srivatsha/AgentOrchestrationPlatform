// File: ConnectionDataTests.cs
// Service-level proofs of the Data tab's routes and of the query test request and read (build-project-connections-b D3, D4, D5 and security amendments SE-B01, SE-B03, SE-B04, SE-B07, SE-B09, SE-B10,
// SE-B14, SE-B16; slice B3a), over the REAL SQL stores of the test database (AGENTPLATFORM_TEST_DATABASE), one tenant and fresh users per test. The registered engines are a fixed stand-in; the Platform
// API never connects to a customer database, so no SQL Server target is needed. The audit seams are recording stand-ins here (the REAL adapters are exercised over HTTP by the Gateway tests).
//   * ConnectionDataTests (this file): list with statuses, SQL and reads-from visibility, save new / replace Draft-only / edit published (new key, old removed), add tables, remove, DATA_ITEM_REQUIRED,
//     the 404 rule, archived, not owned, contributors cannot approve, the pure check route and its limit, choices with kind labels and waiting operations.
//   * OperationKeyRuleTests (OperationKeyRuleTests.cs) and QueryTestRequestTests (QueryTestRequestTests.cs) share the DataSupport helpers defined here.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;


namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Records the query test audit events; can be told to fail the required write.</summary>
internal sealed class RecordingQueryTestAudit : IQueryTestAudit
{
    /// <summary>Every event: (event, required).</summary>
    public List<(QueryTestAuditEvent Event, bool Required)> Events { get; } = new();

    /// <summary>True makes the required write throw (the audit store is "down").</summary>
    public bool FailRequired { get; set; }

    /// <inheritdoc/>
    public Task RecordAsync(QueryTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        if (required && FailRequired)
        {
            throw new InvalidOperationException("audit down");
        }

        Events.Add((auditEvent, required));
        return Task.CompletedTask;
    }
}

/// <summary>One caller with the data services over the real stores.</summary>
internal sealed record DataActor(RelActor Rel, IConnectionDataService Data, IQueryTestService Tests, RecordingQueryTestAudit Audit, Guid TenantId, Guid UserId, RecordingWizardAudit? WizardAudit = null);

/// <summary>Builders and oracles for the data tests.</summary>
internal static class DataSupport
{
    /// <summary>The query every test saves.</summary>
    public const string VendorQuery = "SELECT VendorId, Name FROM dbo.Vendors WHERE VendorId = @id";

    /// <summary>A proposal with a table whose KEY clashes with an existing one (read_orders) but names another object.</summary>
    public const string ClashProposal = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"proposal","description":"d"},"auth":{"type":"databaseLogin"},
         "operations":[
          {"key":"read_orders","displayName":"Read Other","description":"Reads rows of dbo.Other (read-only).","kind":"readTable","objectKind":"view","object":{"schema":"dbo","name":"Other"},
           "columns":[{"name":"OtherId","type":"int"}],"keyColumns":["OtherId"]},
          {"key":"read_vendors","displayName":"Read Vendors","description":"Reads rows of dbo.Vendors (read-only).","kind":"readTable","objectKind":"table","object":{"schema":"dbo","name":"Vendors"},
           "columns":[{"name":"VendorId","type":"int"}],"keyColumns":["VendorId"]}]}
        """;

    /// <summary>Builds the real data services for a caller.</summary>
    public static DataActor Act(Guid tenantId, Guid userId, IEnumerable<string> codes, RecordingQueryTestAudit? audit = null, QueryCheckRateLimiter? limiter = null)
    {
        var codeList = codes.ToArray();
        audit ??= new RecordingQueryTestAudit();
        var guard = GuardFor(tenantId, userId, codeList);
        var wizardAudit = new RecordingWizardAudit();
        var rel = RelationalWizardSupport.Act(tenantId, userId, codeList, wizardAudit, new RecordingRelationalAudit());
        var jobs = new SqlRelationalJobStore(ConnectionString);
        var dataStore = new SqlConnectionDataStore(ConnectionString);
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var data = new ConnectionDataService(
            dataStore, new SqlConnectionWizardStore(ConnectionString), new SqlRelationalDetailsStore(ConnectionString), jobs, new FixedEngines(true), validator, guard,
            limiter ?? new QueryCheckRateLimiter(), NullLogger<ConnectionDataService>.Instance);
        var tests = new QueryTestService(dataStore, jobs, guard, NullLogger<QueryTestService>.Instance, audit);
        return new DataActor(rel, data, tests, audit, tenantId, userId, wizardAudit);
    }

    /// <summary>A fixed tenant (Test Main by default) with a maker, a checker (publisher) and a viewer who only holds agents.view, all fixed users.</summary>
    /// <param name="inTenant">The fixed tenant to use: null for Test Main, <see cref="FixedTestData.AcmeCorp"/> for a foreign tenant that only probes, or <see cref="FixedTestData.TestSettings"/> when the caller holds its lock and the tenant keeps durable rows.</param>
    public static async Task<(Guid TenantId, DataActor Maker, DataActor Checker, DataActor Viewer)> NewTenantAsync(Guid? inTenant = null)
    {
        var tenant = await TenantAsync(inTenant);
        return (tenant, Act(tenant, UserFor(tenant, 0), MakerCodes), Act(tenant, UserFor(tenant, 1), CheckerCodes), Act(tenant, UserFor(tenant, 2), new[] { "agents.view" }));
    }

    /// <summary>Creates a SQL Server connection with one ticked table (read_orders), submits it and has the checker approve it: the connection is ACTIVE with that table Published.</summary>
    public static async Task<Guid> ActiveConnectionAsync(DataActor maker, DataActor checker)
    {
        var saved = await maker.Rel.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await maker.Rel.Relational.RequestJobAsync(saved.ConnectionId, "discover", default);
        await RelationalWizardSupport.CompleteIntrospectionAsync(job.JobId);
        await maker.Rel.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("data"), selection: new RelationalDiscoverySelection(job.JobId, new[] { "read_orders" })), default);
        await ApproveAsync(maker, checker, saved.ConnectionId);
        return saved.ConnectionId;
    }

    /// <summary>
    /// The maker submits the connection's Draft and the checker approves it. Since slice B3b (owner change 2026-11-27) approving a new or changed query needs a Connection Test that checked the login
    /// is read-only, so by default a clean Test is recorded first (<paramref name="readOnlyCheck"/>).
    /// </summary>
    public static async Task ApproveAsync(DataActor maker, DataActor checker, Guid connectionId, bool readOnlyCheck = true)
    {
        if (readOnlyCheck)
        {
            await RecordTestAsync(maker, connectionId, null);
        }

        var submission = await maker.Rel.Approvals.SubmitAsync(connectionId, default);
        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
    }

    /// <summary>
    /// Plays the Runner for a Connection Test of the connection's Draft revision: the job is requested through the real service, claimed and Completed OK with the given warning codes (a test oracle, plain
    /// SQL as the database owner; null or empty means the login reported no write right).
    /// </summary>
    public static async Task<Guid> RecordTestAsync(DataActor maker, Guid connectionId, string? warningCodes, bool bindTarget = true)
    {
        var job = await maker.Rel.Relational.RequestJobAsync(connectionId, "test", default);
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N't' WHERE JobId = @J;", ("@J", job.JobId));
        var hash = bindTarget ? await DraftTargetHashAsync(connectionId) : null;
        await ExecAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', WarningCodes = @W, ElapsedMs = 5, TestedTargetSha256 = @H WHERE JobId = @J;",
            ("@J", job.JobId), ("@W", warningCodes), ("@H", hash));
        return job.JobId;
    }

    /// <summary>
    /// The tested-target digest the Runner would record for the connection's Draft revision as it is NOW (SE-B11): the shared WriteRightsTarget.Hash over the revision's credential pair and
    /// its details (a test oracle reading the rows as the database owner).
    /// </summary>
    public static async Task<string> DraftTargetHashAsync(Guid connectionId)
    {
        const string from = @" FROM connectors.ConnectionRevisions r INNER JOIN connectors.RelationalConnectionDetails d ON d.RevisionId = r.RevisionId AND d.TenantId = r.TenantId
                               WHERE r.ConnectionId = @C AND r.Status = N'Draft';";
        var type = await TextAsync("SELECT r.CredentialTargetType" + from, ("@C", connectionId));
        var scope = await TextAsync("SELECT r.CredentialScopeName" + from, ("@C", connectionId));
        var server = await TextAsync("SELECT d.ServerName" + from, ("@C", connectionId));
        var port = await TextAsync("SELECT CONVERT(NVARCHAR(10), d.Port)" + from, ("@C", connectionId));
        var database = await TextAsync("SELECT d.DatabaseName" + from, ("@C", connectionId));
        return AgentPlatform.RelationalEngine.Domain.WriteRightsTarget.Hash(type, scope, server!, int.Parse(port!, System.Globalization.CultureInfo.InvariantCulture), database!);
    }

    /// <summary>A valid query save request.</summary>
    public static SaveQueryRequest Query(string name = "Vendor by id", string? key = null, string sql = VendorQuery, string? description = null) =>
        new(key, name, description ?? "Finds one vendor.", sql, new[] { new QueryParameterInput("id", "integer", true) }, new[] { new QueryColumnInput("VendorId", "int"), new QueryColumnInput("Name", "nvarchar") });

    /// <summary>Marks a Discover job Completed with a proposal (a test oracle: what the Runner does).</summary>
    public static async Task<Guid> DiscoverAsync(DataActor actor, Guid connectionId, string proposal)
    {
        var job = await actor.Rel.Relational.RequestJobAsync(connectionId, "discover", default);
        await RelationalWizardSupport.CompleteIntrospectionAsync(job.JobId, proposal);
        return job.JobId;
    }

    /// <summary>The Draft manifest of the connection's definition, or null.</summary>
    public static Task<string?> DraftManifestAsync(Guid connectionId) =>
        TextAsync(@"SELECT TOP (1) v.ManifestJson FROM connectors.ConnectorDefinitionVersions v INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId
                    WHERE c.ConnectionId = @C AND v.Status = N'Draft';", ("@C", connectionId));

    /// <summary>The newest Published manifest of the connection's definition.</summary>
    public static Task<string?> PublishedManifestAsync(Guid connectionId) =>
        TextAsync(@"SELECT TOP (1) v.ManifestJson FROM connectors.ConnectorDefinitionVersions v INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId
                    WHERE c.ConnectionId = @C AND v.Status = N'Published' ORDER BY v.VersionNumber DESC;", ("@C", connectionId));

    /// <summary>The operation keys of a manifest, in order.</summary>
    public static string[] Keys(string? manifest)
    {
        using var document = JsonDocument.Parse(manifest!);
        return document.RootElement.GetProperty("operations").EnumerateArray().Select(o => o.GetProperty("key").GetString()!).ToArray();
    }

    /// <summary>One operation of a manifest as JSON.</summary>
    public static JsonElement Operation(string? manifest, string key)
    {
        using var document = JsonDocument.Parse(manifest!);
        return document.RootElement.GetProperty("operations").EnumerateArray().Single(o => o.GetProperty("key").GetString() == key).Clone();
    }
}

/// <summary>The Data tab's list and saves.</summary>
public sealed class ConnectionDataTests : SettingsTenantTests
{
    /// <summary>D1, D3: the list computes every status: approved, draft, waitingForApproval (a Pending submission covers it) and removedWhenApproved; kinds come from objectKind or tableOrView; canEdit and owned are reported.</summary>
    [Fact]
    public async Task List_ComputesTheStatuses()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);

        var approved = await maker.Data.ListAsync(connection, default);
        Assert.Equal(("approved", "tableOrView", true, true), (approved.Items.Single().Status, approved.Items.Single().Kind, approved.CanEdit, approved.Owned));
        Assert.Equal("dbo.Orders", approved.Items.Single().SchemaObject);
        Assert.Equal("approved", (await maker.Data.ListAsync(connection, default)).Items.Single().Status);

        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);
        await maker.Data.AddTablesAsync(connection, new AddTablesRequest(job, new[] { "read_vendors" }), default);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        var draft = await maker.Data.ListAsync(connection, default);
        Assert.Equal(new[] { "approved", "draft", "draft" }, draft.Items.Select(i => i.Status).ToArray());
        Assert.Equal("table", draft.Items.Single(i => i.Key == "read_vendors").Kind);
        Assert.Equal("query", draft.Items.Single(i => i.DisplayName == "Vendor by id").Kind);
        Assert.Equal("Approved", draft.Submission!.Status); // the newest submission is the one that approved the connection

        await DataSupport.RecordTestAsync(maker, connection, null); // approving a new query needs a Connection Test that found the login read-only (owner rule, B3b)
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);
        var waiting = await maker.Data.ListAsync(connection, default);
        Assert.Equal(new[] { "approved", "waitingForApproval", "waitingForApproval" }, waiting.Items.Select(i => i.Status).ToArray());
        Assert.Equal(("Pending", submission.SubmissionId), (waiting.Submission!.Status, waiting.Submission.SubmissionId));
        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);

        await maker.Data.RemoveItemAsync(connection, "read_vendors", default);
        var removed = await maker.Data.ListAsync(connection, default);
        Assert.Equal("removedWhenApproved", removed.Items.Single(i => i.Key == "read_vendors").Status);
        Assert.Equal(2, removed.Items.Count(i => i.Status == "approved"));
    }

    /// <summary>SE-B14: SQL text and reads-from are null for a caller with agents.view only, present for connectors.manage and for connectors.publish; the viewer cannot edit.</summary>
    [Fact]
    public async Task List_HidesSqlAndReadsFromFromViewOnlyCallers()
    {
        var (_, maker, checker, viewer) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection);

        var asViewer = (await viewer.Data.ListAsync(connection, default)).Items.Single(i => i.Kind == "query");
        var asMaker = (await maker.Data.ListAsync(connection, default)).Items.Single(i => i.Kind == "query");
        var publisherOnly = DataSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), new[] { "agents.view", "connectors.publish" });
        var asPublisher = (await publisherOnly.Data.ListAsync(connection, default)).Items.Single(i => i.Kind == "query");

        Assert.Null(asViewer.Sql);
        Assert.Null(asViewer.ReadsFrom);
        Assert.Equal(DataSupport.VendorQuery, asMaker.Sql);
        Assert.Equal(new[] { "dbo.Vendors" }, asMaker.ReadsFrom);
        Assert.Equal(DataSupport.VendorQuery, asPublisher.Sql);
        Assert.Equal(new[] { "dbo.Vendors" }, asPublisher.ReadsFrom);
        Assert.Equal(new[] { "id" }, asViewer.Inputs.Select(i => i.Name).ToArray());
        Assert.False((await viewer.Data.ListAsync(connection, default)).CanEdit);
        Assert.Equal(new[] { "VendorId", "Name" }, asViewer.Columns.Select(c => c.Name).ToArray());
    }

    /// <summary>D3: a new query is saved to the Draft under a derived key (unique across every version); the Draft is a contributor save (the saver cannot approve); an existing Draft-only query is replaced in place under its key.</summary>
    [Fact]
    public async Task SaveQuery_NewThenReplaceDraftOnly()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);

        var first = await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        var again = await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        var replaced = await maker.Data.SaveQueryAsync(connection, DataSupport.Query(name: "Renamed vendor lookup", key: first.Keys[0], description: "Changed text."), default);

        Assert.Equal(("query-saved", true), (first.Action, first.Saved));
        Assert.Equal(new[] { "vendor_by_id" }, first.Keys.ToArray());
        Assert.Equal("vendor_by_id_2", again.Keys[0]);
        Assert.Equal("query-replaced", replaced.Action);
        var manifest = await DataSupport.DraftManifestAsync(connection);
        Assert.Equal(new[] { "read_orders", "vendor_by_id", "vendor_by_id_2" }, DataSupport.Keys(manifest));
        Assert.Equal("Renamed vendor lookup", DataSupport.Operation(manifest, "vendor_by_id").GetProperty("displayName").GetString());
        Assert.Equal(DataSupport.VendorQuery, DataSupport.Operation(manifest, "vendor_by_id").GetProperty("sql").GetString());
        Assert.NotNull(first.RevisionId);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionDraftContributors WHERE RevisionId = @R AND UserId = @U;", ("@R", first.RevisionId), ("@U", maker.UserId)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", connection)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Active';", ("@C", connection)));
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalConnectionDetails d INNER JOIN connectors.ConnectionRevisions r ON r.RevisionId = d.RevisionId WHERE r.ConnectionId = @C;", ("@C", connection)));
    }

    /// <summary>D5: editing a query that is in a Published version saves it under a NEW key (_2) and removes the old key in the same Draft; the old key stays approved until the Draft is approved; the new one is a draft.</summary>
    [Fact]
    public async Task EditPublishedQuery_SavesUnderANewKey_AndRemovesTheOldOne()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection);

        var edited = await maker.Data.SaveQueryAsync(connection, DataSupport.Query(key: "vendor_by_id", sql: "SELECT VendorId, Name FROM dbo.Vendors WHERE VendorId = @id AND Name IS NOT NULL"), default);

        Assert.Equal(("query-replaced", "vendor_by_id_2", "vendor_by_id"), (edited.Action, edited.Keys[0], edited.ReplacedKey));
        Assert.Equal(new[] { "read_orders", "vendor_by_id_2" }, DataSupport.Keys(await DataSupport.DraftManifestAsync(connection)));
        Assert.Equal(new[] { "read_orders", "vendor_by_id" }, DataSupport.Keys(await DataSupport.PublishedManifestAsync(connection)));
        var list = await maker.Data.ListAsync(connection, default);
        Assert.Equal("removedWhenApproved", list.Items.Single(i => i.Key == "vendor_by_id").Status);
        Assert.Equal("draft", list.Items.Single(i => i.Key == "vendor_by_id_2").Status);
        var third = await maker.Data.SaveQueryAsync(connection, DataSupport.Query(key: "vendor_by_id_2", sql: DataSupport.VendorQuery), default);
        Assert.Equal("vendor_by_id_2", third.Keys[0]); // a Draft-only key is replaced in place
    }

    /// <summary>D3 and the shared validators: a refused text is 400 QUERY_INVALID with the specific code and a masked path (never the SQL); a write template, a comment and an undeclared input are each refused and nothing is stored.</summary>
    [Fact]
    public async Task SaveQuery_RefusedTextIsQueryInvalid_WithoutTheSql()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var cases = new (string Sql, string Code)[]
        {
            ("DELETE FROM dbo.Vendors WHERE VendorId = @id", "QUERY_NOT_READ_ONLY"),
            ("SELECT VendorId, Name FROM dbo.Vendors -- hi", "COMMENT_NOT_ALLOWED"),
            ("SELECT VendorId, Name FROM dbo.Vendors WHERE VendorId = @id AND Name = @other", "PARAMETER_NOT_DECLARED"),
            ("SELECT VendorId, Name FROM dbo.Vendors", "PARAMETER_UNUSED"),
        };

        foreach (var (sql, code) in cases)
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Data.SaveQueryAsync(connection, DataSupport.Query(sql: sql), default));
            Assert.Equal("QUERY_INVALID", refused.Code);
            Assert.Contains(refused.Details!, d => d.Code == code && d.Path == "$.sql");
            Assert.DoesNotContain(refused.Details!, d => d.Message.Contains("Vendors", StringComparison.Ordinal));
        }

        Assert.Null(await DataSupport.DraftManifestAsync(connection));
        var tooManyColumns = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Data.SaveQueryAsync(connection, DataSupport.Query() with { Columns = Array.Empty<QueryColumnInput>() }, default));
        Assert.Contains(tooManyColumns.Details!, d => d.Code == "COLUMNS_REQUIRED");
    }

    /// <summary>D3: adding tables from a Completed Discover job: an object already present is left alone (no change), a key that clashes with another object takes a numeric suffix, nothing is ever dropped, and objectKind is carried into the list.</summary>
    [Fact]
    public async Task AddTables_DedupesObjects_AndSuffixesClashingKeys()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);

        var added = await maker.Data.AddTablesAsync(connection, new AddTablesRequest(job, new[] { "read_orders", "read_vendors" }), default);
        var plain = await DataSupport.DiscoverAsync(maker, connection, RelationalWizardSupport.ProposalJson);
        var nothing = await maker.Data.AddTablesAsync(connection, new AddTablesRequest(plain, new[] { "read_orders" }), default);

        Assert.Equal(new[] { "read_orders_2", "read_vendors" }, added.Keys.ToArray());
        Assert.Equal(("items-added", true), (added.Action, added.Saved));
        Assert.False(nothing.Saved); // dbo.Orders is already there: no change
        var manifest = await DataSupport.DraftManifestAsync(connection);
        Assert.Equal(new[] { "read_orders", "read_orders_2", "read_vendors" }, DataSupport.Keys(manifest));
        Assert.Equal("view", DataSupport.Operation(manifest, "read_orders_2").GetProperty("objectKind").GetString());
        var kinds = (await maker.Data.ListAsync(connection, default)).Items.ToDictionary(i => i.Key, i => i.Kind);
        Assert.Equal(("tableOrView", "view", "table"), (kinds["read_orders"], kinds["read_orders_2"], kinds["read_vendors"]));
    }

    /// <summary>D3: a selection that names nothing, an unknown key, another connection's job, and a job that is not Completed are all the same 400 DISCOVERY_SELECTION_INVALID.</summary>
    [Fact]
    public async Task AddTables_RefusesBadSelections()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var other = await DataSupport.ActiveConnectionAsync(maker, checker);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);
        var foreignJob = await DataSupport.DiscoverAsync(maker, other, DataSupport.ClashProposal);
        var open = await maker.Rel.Relational.RequestJobAsync(connection, "discover", default);

        foreach (var request in new[]
        {
            new AddTablesRequest(job, Array.Empty<string>()), new AddTablesRequest(job, new[] { "nope" }), new AddTablesRequest(foreignJob, new[] { "read_vendors" }),
            new AddTablesRequest(open.JobId, new[] { "read_vendors" }), new AddTablesRequest(null, new[] { "read_vendors" }), new AddTablesRequest(Guid.NewGuid(), new[] { "read_vendors" }),
        })
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Data.AddTablesAsync(connection, request, default));
            Assert.Equal("DISCOVERY_SELECTION_INVALID", refused.Code);
        }
    }

    /// <summary>D3: removing an item changes only the Draft (the item stays approved until approval); the last data item cannot be removed (400 DATA_ITEM_REQUIRED); an unknown key is the 404.</summary>
    [Fact]
    public async Task Remove_KeepsTheLastItem()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);

        var removed = await maker.Data.RemoveItemAsync(connection, "vendor_by_id", default);
        var last = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Data.RemoveItemAsync(connection, "read_orders", default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Data.RemoveItemAsync(connection, "missing_key", default));

        Assert.Equal(("item-removed", 1), (removed.Action, removed.ItemCount));
        Assert.Equal("DATA_ITEM_REQUIRED", last.Code);
        Assert.Equal(new[] { "read_orders" }, DataSupport.Keys(await DataSupport.DraftManifestAsync(connection)));
        Assert.Equal(new[] { "read_orders" }, DataSupport.Keys(await DataSupport.PublishedManifestAsync(connection)));
    }

    /// <summary>The 404 rule: a connection of another tenant and a missing one are the same 404 for list and every write; a viewer cannot write (403); another tenant's Discover job is not usable.</summary>
    [Fact]
    public async Task ForeignAndMissingConnections_AreTheSame404()
    {
        var (_, maker, checker, viewer) = await DataSupport.NewTenantAsync(HeldTenant);
        var (_, outsider, _, _) = await DataSupport.NewTenantAsync(FixedTestData.AcmeCorp);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);

        foreach (var id in new[] { connection, Guid.NewGuid() })
        {
            await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Data.ListAsync(id, default));
            await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Data.SaveQueryAsync(id, DataSupport.Query(), default));
            await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Data.AddTablesAsync(id, new AddTablesRequest(job, new[] { "read_vendors" }), default));
            await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => outsider.Data.RemoveItemAsync(id, "read_orders", default));
        }

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Data.SaveQueryAsync(connection, DataSupport.Query(), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Data.RemoveItemAsync(connection, "read_orders", default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Data.CheckAsync(connection, new QueryCheckRequest("SELECT 1"), default));
        Assert.Null(await DataSupport.DraftManifestAsync(connection));
    }

    /// <summary>An archived connection refuses every write with 409 CONNECTION_ARCHIVED; a connection on a shared (legacy) definition refuses with 409 DEFINITION_NOT_OWNED and reports owned=false, canEdit=false.</summary>
    [Fact]
    public async Task Archived_AndNotOwned_AreRefused()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var archived = await DataSupport.ActiveConnectionAsync(maker, checker);
        var legacy = await LegacyConnectionAsync(maker, checker);
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", maker.UserId), ("@C", archived));

        var a1 = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Data.SaveQueryAsync(archived, DataSupport.Query(), default));
        var a2 = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Data.RemoveItemAsync(archived, "read_orders", default));
        var n1 = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Data.SaveQueryAsync(legacy, DataSupport.Query(), default));
        var n2 = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Data.RemoveItemAsync(legacy, "read_orders", default));

        Assert.Equal(("CONNECTION_ARCHIVED", "CONNECTION_ARCHIVED"), (a1.Code, a2.Code));
        Assert.Equal(("DEFINITION_NOT_OWNED", "DEFINITION_NOT_OWNED"), (n1.Code, n2.Code));
        var list = await maker.Data.ListAsync(legacy, default);
        Assert.Equal((false, false), (list.Owned, list.CanEdit));
        Assert.Single(list.Items);
    }

    /// <summary>A connection that sits on a shared definition the connection does not own (a legacy Relational definition published through the legacy routes), made by plain SQL.</summary>
    private static async Task<Guid> LegacyConnectionAsync(DataActor maker, DataActor checker)
    {
        const string manifest = """
            {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"Legacy","description":"d"},"auth":{"type":"databaseLogin"},
             "operations":[{"key":"get_po","displayName":"Get","description":"d","kind":"approvedQuery","sql":"SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po",
               "parameters":[{"name":"po","type":"string","required":true,"maxLength":40}],"columns":[{"name":"PoNumber","type":"varchar"}]}]}
            """;
        var created = await maker.Rel.Definitions.CreateAsync(new NewDefinition(FixedTestData.UniqueName("leg"), "Relational", "SqlServer", "Legacy lab", "d", "database"), manifest, default);
        var draft = await checker.Rel.Definitions.GetVersionAsync(created.DefinitionVersionId, default);
        await checker.Rel.Definitions.PublishAsync(created.DefinitionVersionId, draft.RowVersion, default);
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, Description, CreatedBy) VALUES (@C, @T, @D, @N, N'legacy', @U);",
            ("@C", id), ("@T", maker.TenantId), ("@D", created.DefinitionId), ("@N", FixedTestData.UniqueName("legacy")), ("@U", maker.UserId));
        return id;
    }

    /// <summary>The data save is a contributor save: the person who saved it cannot approve it even with connectors.publish (the existing approval rule), a second person can, and a Pending submission is superseded by a later data save.</summary>
    [Fact]
    public async Task ContributorCannotApprove_AndASaveSupersedesAPendingSubmission()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await checker.Data.SaveQueryAsync(connection, DataSupport.Query(), default); // the checker becomes a contributor
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);
        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));
        var second = DataSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), CheckerCodes);
        var secondView = await second.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(name: "Another lookup"), default); // supersedes the Pending submission
        var superseded = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => second.Rel.Approvals.ApproveAsync(submission.SubmissionId, secondView.RevisionRowVersion, new ApprovalEcho(secondView.ManifestSha256, secondView.RevisionSha256), default));

        Assert.Equal("SUBMISSION_STALE", superseded.Code);
        Assert.Equal("Superseded", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
        Assert.Equal("Superseded", (await maker.Data.ListAsync(connection, default)).Submission!.Status);
    }

    /// <summary>The pure check: accepted text reports inputs and reads-from; every refusal in the deny corpus has its code, a position and a fixed message that never contains the query; undeclared and unused inputs are reported when parameters are given; the 61st call in a minute is 429 CHECK_RATE_LIMITED.</summary>
    [Fact]
    public async Task Check_CodesPositionsMessages_AndTheLimit()
    {
        var (_, maker, _, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var ok = await maker.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT v.VendorId FROM dbo.Vendors v INNER JOIN dbo.Orders o ON o.VendorId = v.VendorId WHERE v.VendorId = @id AND v.Name = '@notAnInput'"), default);
        Assert.True(ok.Accepted);
        Assert.Equal(new[] { "id" }, ok.InputsFound);
        Assert.Equal(new[] { "dbo.Vendors", "dbo.Orders" }, ok.ReadsFrom);
        Assert.Null(ok.Code);

        var corpus = new[]
        {
            "INSERT INTO dbo.T (A) VALUES (1)", "UPDATE dbo.T SET A = 1", "DELETE FROM dbo.T", "DROP TABLE dbo.T", "CREATE TABLE dbo.T (A int)", "ALTER TABLE dbo.T ADD B int",
            "EXEC sp_who", "EXEC xp_cmdshell 'dir'", "SELECT A FROM dbo.T; SELECT B FROM dbo.T", "SELECT A INTO dbo.T2 FROM dbo.T", "SELECT A FROM dbo.T -- hi", "SELECT A /* x */ FROM dbo.T",
            "SELECT A FROM #temp", "SELECT A FROM OPENROWSET('x','y','z')", "SELECT A FROM OPENQUERY(s, 'x')", "SELECT A FROM db.dbo.T", "SELECT A FROM srv.db.dbo.T", "SELECT A FROM sys.objects",
            "SELECT * FROM dbo.T", "SELECT A FROM dbo.T OPTION (RECOMPILE)", "SELECT A FROM dbo.T WITH (NOLOCK)", "WAITFOR DELAY '00:00:05'",
        };
        foreach (var sql in corpus)
        {
            var refused = await maker.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest(sql), default);
            Assert.False(refused.Accepted, sql);
            Assert.NotNull(refused.Code);
            Assert.Empty(refused.ReadsFrom);
            Assert.False(string.IsNullOrWhiteSpace(refused.Message));
            Assert.DoesNotContain(sql, refused.Message!, StringComparison.Ordinal);
        }

        var comment = await maker.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT A FROM dbo.T -- hi"), default);
        Assert.Equal(("COMMENT_NOT_ALLOWED", 20), (comment.Code, comment.Position));
        var undeclared = await maker.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT A FROM dbo.T WHERE A = @x", Array.Empty<QueryParameterInput>()), default);
        var unused = await maker.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT A FROM dbo.T", new[] { new QueryParameterInput("x", "string") }), default);
        Assert.Equal(("PARAMETER_NOT_DECLARED", "PARAMETER_UNUSED"), (undeclared.Code, unused.Code));

        var clock = new ManualClock();
        var limited = DataSupport.Act(maker.TenantId, UserFor(maker.TenantId, 6), MakerCodes, limiter: new QueryCheckRateLimiter(clock));
        for (var i = 0; i < QueryCheckRateLimiter.MaxPerWindow; i++)
        {
            await limited.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT A FROM dbo.T"), default);
        }

        var tooMany = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => limited.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT A FROM dbo.T"), default));
        Assert.Equal("CHECK_RATE_LIMITED", tooMany.Code);
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True((await limited.Data.CheckAsync(Guid.NewGuid(), new QueryCheckRequest("SELECT A FROM dbo.T"), default)).Accepted);
    }

    /// <summary>D6: the link choices carry a kindLabel per operation (Table or view for a legacy readTable, Table, View, Query) and waitingOperations lists the Draft-only keys; a request still accepts only keys of the latest Published version.</summary>
    [Fact]
    public async Task Choices_CarryKindLabels_AndWaitingOperations()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);
        await maker.Data.AddTablesAsync(connection, new AddTablesRequest(job, new[] { "read_orders", "read_vendors" }), default);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        var links = new SqlProjectConnectionLinkStore(ConnectionString);

        var published = await links.ListOperationsAsync(maker.TenantId, connection, default);
        var waiting = await links.ListWaitingOperationsAsync(maker.TenantId, connection, default);

        Assert.Equal(("read_orders", "Table or view", "Table"), (published.Single().Key, published.Single().Label, published.Single().Kind));
        Assert.Equal(new[] { "read_orders_2", "read_vendors", "vendor_by_id" }, waiting.Select(w => w.Key).ToArray());
        Assert.Equal(new[] { "View", "Table", "Query" }, waiting.Select(w => w.Label).ToArray());
        await DataSupport.ApproveAsync(maker, checker, connection);
        var approved = await links.ListOperationsAsync(maker.TenantId, connection, default);
        Assert.Equal(new[] { "Table or view", "View", "Table", "Query" }, approved.Select(w => w.Label).ToArray());
        Assert.Empty(await links.ListWaitingOperationsAsync(maker.TenantId, connection, default));
        Assert.Equal("Indexed view", LinkOperationReader.KindLabelOf(JsonDocument.Parse("""{"key":"k","kind":"readTable","objectKind":"indexedView"}""").RootElement));
        Assert.Equal("Materialized view", LinkOperationReader.KindLabelOf(JsonDocument.Parse("""{"key":"k","kind":"readTable","objectKind":"materializedView"}""").RootElement));
    }

    /// <summary>A clock tests move by hand.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        /// <inheritdoc/>
        public override DateTimeOffset GetUtcNow() => _now;

        /// <summary>Moves the clock forward.</summary>
        /// <param name="by">How far.</param>
        public void Advance(TimeSpan by) => _now += by;
    }
}
