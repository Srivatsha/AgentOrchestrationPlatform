// File: OperationKeyRuleTests.cs
// Proofs of SE-B10 / D5 ("an operation key keeps its meaning"; closes part A residual R-P1 for Relational definitions) on EVERY path that writes a Relational Draft or publishes a Relational version:
// the data routes (over a Draft forged by SQL, because the stores now refuse a reuse themselves), the wizard save, the legacy definition routes (draft save, publish, manifest import), a key removed in
// one version and re-added in a later one with other SQL, a sensitive flag lowered, and the allowed widening: a readTable gains a column. The service-level tests run over the REAL SQL stores of the test
// database (AGENTPLATFORM_TEST_DATABASE), one tenant per test. Refusals are 400 OPERATION_KEY_REUSED with the key and a fixed reason word, never the SQL.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>D5 on every Draft-save and publish path of a Relational definition.</summary>
public sealed class OperationKeyRuleTests : SettingsTenantTests
{
    private const string Header = """{"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},"operations":[""";

    /// <summary>Test helper: query.</summary>
    private static string Query(string key, string sql, string name = "PoNumber") =>
        $$"""{"key":"{{key}}","displayName":"Q {{key}}","description":"d","kind":"approvedQuery","sql":"{{sql}}","parameters":[{"name":"po","type":"string","required":true,"maxLength":40}],"columns":[{"name":"{{name}}","type":"varchar"}]}""";

    /// <summary>Test helper: table.</summary>
    private static string Table(string key, string table, string columns) =>
        $$"""{"key":"{{key}}","displayName":"T {{key}}","description":"d","kind":"readTable","object":{"schema":"dbo","name":"{{table}}"},"columns":[{{columns}}],"keyColumns":["A"]}""";

    /// <summary>Test helper: manifest.</summary>
    private static string Manifest(params string[] operations) => Header + string.Join(",", operations) + "]}";

    private const string SqlA = "SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po";
    private const string SqlB = "SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po AND PoNumber IS NOT NULL";

    /// <summary>Creates a legacy Relational definition whose version 1 is Published (the maker authors, the checker publishes).</summary>
    private static async Task<(Guid DefinitionId, Guid VersionId)> PublishedAsync(DataActor maker, DataActor checker, string manifest)
    {
        var created = await maker.Rel.Definitions.CreateAsync(new NewDefinition(FixedTestData.UniqueName("key"), "Relational", "SqlServer", "Lab", "d", "database"), manifest, default);
        await PublishVersionAsync(checker, created.DefinitionVersionId);
        return (created.DefinitionId, created.DefinitionVersionId);
    }

    /// <summary>Test helper: publish version.</summary>
    private static async Task PublishVersionAsync(DataActor checker, Guid versionId)
    {
        var draft = await checker.Rel.Definitions.GetVersionAsync(versionId, default);
        await checker.Rel.Definitions.PublishAsync(versionId, draft.RowVersion, default);
    }

    /// <summary>R-P1: the data routes refuse a Draft that was forged (by SQL) to change what a published key reads: the next data save builds from that Draft and the store refuses it under the definition lock, saving nothing.</summary>
    [Fact]
    public async Task DataRoutes_RefuseAForgedDraft()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await ExecAsync(
            @"UPDATE v SET ManifestJson = REPLACE(ManifestJson, N'""name"":""Orders""', N'""name"":""Secrets""') FROM connectors.ConnectorDefinitionVersions v
              INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId WHERE c.ConnectionId = @C AND v.Status = N'Draft';", ("@C", connection));

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Data.SaveQueryAsync(connection, DataSupport.Query(name: "Another"), default));
        var removal = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Data.RemoveItemAsync(connection, "vendor_by_id", default));

        Assert.Equal(("OPERATION_KEY_REUSED", "OPERATION_KEY_REUSED"), (refused.Code, removal.Code));
        Assert.Contains(refused.Details!, d => d.Code == "OPERATION_KEY_REUSED" && d.Path.Contains("read_orders", StringComparison.Ordinal));
        Assert.DoesNotContain(refused.Details!, d => d.Message.Contains("Secrets", StringComparison.Ordinal));
        Assert.Contains("Secrets", await DataSupport.DraftManifestAsync(connection) ?? string.Empty, StringComparison.Ordinal); // nothing was saved over the forged Draft
    }

    /// <summary>R-P1: the wizard save refuses an explicit manifest that changes what a published key reads, and accepts the same manifest under a new key.</summary>
    [Fact]
    public async Task WizardSave_RefusesAKeyReuse()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var published = (await DataSupport.PublishedManifestAsync(connection))!;
        var forged = published.Replace("\"name\":\"Orders\"", "\"name\":\"Secrets\"", StringComparison.Ordinal);
        Assert.NotEqual(published, forged);
        var request = RelationalWizardSupport.Save(connectionId: connection, name: FixedTestData.UniqueName("renamed")) with { ManifestJson = forged };

        var nameBefore = await TextAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection));
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Rel.Wizard.SaveDraftAsync(request, default));
        Assert.Equal(nameBefore, await TextAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection))); // the refusal rolled the whole save back
        var renamedKey = forged.Replace("\"key\":\"read_orders\"", "\"key\":\"read_secrets\"", StringComparison.Ordinal);
        var allowed = await maker.Rel.Wizard.SaveDraftAsync(request with { ManifestJson = renamedKey }, default);

        Assert.Equal("OPERATION_KEY_REUSED", refused.Code);
        Assert.StartsWith("tst-renamed-", await TextAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection)), StringComparison.Ordinal);
        Assert.NotNull(allowed.DefinitionVersionId);
    }

    /// <summary>R-P1: the legacy PUT draft route refuses a published key with other SQL (the saved Draft is untouched), and accepts a new key.</summary>
    [Fact]
    public async Task LegacyDraftSave_RefusesAKeyReuse()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var (definition, _) = await PublishedAsync(maker, checker, Manifest(Query("get_po", SqlA)));

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Query("get_po", SqlB)), default));
        var fine = await maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Query("get_po", SqlA), Query("get_po_2", SqlB)), default);

        Assert.Equal("OPERATION_KEY_REUSED", refused.Code);
        Assert.NotEqual(Guid.Empty, fine);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND Status = N'Draft';", ("@D", definition)));
    }

    /// <summary>R-P1: the legacy manifest import into an existing Relational definition refuses a key reuse too.</summary>
    [Fact]
    public async Task LegacyManifestImport_RefusesAKeyReuse()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var (definition, _) = await PublishedAsync(maker, checker, Manifest(Query("get_po", SqlA)));

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Rel.Definitions.ImportManifestAsync(Manifest(Query("get_po", SqlB)), new ImportTarget(definition, null, null, null, null), default));
        var fine = await maker.Rel.Definitions.ImportManifestAsync(Manifest(Query("get_po", SqlA), Query("get_po_2", SqlB)), new ImportTarget(definition, null, null, null, null), default);

        Assert.Equal("OPERATION_KEY_REUSED", refused.Code);
        Assert.Equal(definition, fine.DefinitionId);
    }

    /// <summary>R-P1: the legacy publish re-checks inside the publish transaction: a Draft forged by SQL (it got past the save check) is refused at publish with OPERATION_KEY_REUSED and stays a Draft.</summary>
    [Fact]
    public async Task LegacyPublish_RechecksUnderTheDefinitionLock()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var (definition, _) = await PublishedAsync(maker, checker, Manifest(Query("get_po", SqlA)));
        var draftId = await maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Query("get_po", SqlA), Query("get_po_2", SqlB)), default);
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = REPLACE(ManifestJson, @Old, @New) WHERE DefinitionVersionId = @V;", ("@Old", "PoNumber = @po\",\"parameters\""), ("@New", "PoNumber <> @po\",\"parameters\""), ("@V", draftId));

        Assert.Contains("<>", (await ExecAndReadAsync(draftId))!, StringComparison.Ordinal);
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(async () => await PublishVersionAsync(checker, draftId));
        Assert.Equal("OPERATION_KEY_REUSED", refused.Code);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", draftId)));
    }

    /// <summary>Reads a version's manifest text by plain SQL.</summary>
    private static Task<string?> ExecAndReadAsync(Guid versionId) => TextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", versionId));

    /// <summary>R-P1: a key removed in version 2 and re-added in version 3 with other SQL is refused (the last published content of the key still binds it); re-adding it unchanged is allowed.</summary>
    [Fact]
    public async Task AKeyRemovedInV2_ReaddedInV3WithOtherSql_IsRefused()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var (definition, _) = await PublishedAsync(maker, checker, Manifest(Query("get_po", SqlA), Query("other", SqlB)));
        var v2 = await maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Query("other", SqlB)), default);
        await PublishVersionAsync(checker, v2);

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Query("other", SqlB), Query("get_po", SqlB)), default));
        var same = await maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Query("other", SqlB), Query("get_po", SqlA)), default);

        Assert.Equal("OPERATION_KEY_REUSED", refused.Code);
        Assert.Contains(refused.Details!, d => d.Path.Contains("get_po", StringComparison.Ordinal));
        Assert.NotEqual(Guid.Empty, same);
    }

    /// <summary>SE-B10: a sensitive column cannot become not sensitive under the same key (it would unmask data for every link that picked the key); a readTable may gain a column (shown to the approver) and lose or retype columns.</summary>
    [Fact]
    public async Task ColumnRule_SensitiveCannotBeLowered_ButColumnsMayBeAdded()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var (definition, _) = await PublishedAsync(maker, checker, Manifest(Table("read_t", "T", """{"name":"A","type":"int"},{"name":"Secret","type":"nvarchar","sensitive":true}""")));

        var lowered = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Table("read_t", "T", """{"name":"A","type":"int"},{"name":"Secret","type":"nvarchar"}""")), default));
        var widened = Manifest(Table("read_t", "T", """{"name":"A","type":"int"},{"name":"Secret","type":"nvarchar","sensitive":true},{"name":"Extra","type":"int"}"""));
        var saved = await maker.Rel.Definitions.SaveDraftAsync(definition, widened, default);
        var changedObject = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Rel.Definitions.SaveDraftAsync(definition, Manifest(Table("read_t", "Other", """{"name":"A","type":"int"}""")), default));

        Assert.Equal("OPERATION_KEY_REUSED", lowered.Code);
        Assert.Contains(lowered.Details!, d => d.Message.Contains("ColumnSensitivityLowered", StringComparison.Ordinal));
        Assert.NotEqual(Guid.Empty, saved);
        Assert.Equal("OPERATION_KEY_REUSED", changedObject.Code);
        var check = OperationKeyGuard.Check(new[] { Manifest(Table("read_t", "T", """{"name":"A","type":"int"},{"name":"Secret","type":"nvarchar","sensitive":true}""")) }, widened)!;
        Assert.True(check.IsAllowed);
        Assert.Equal(new[] { "Extra" }, check.ColumnAdditions.Single().Columns.ToArray());
    }

    /// <summary>The key rule is for Relational definitions only: an HTTP definition (R-P1 stays open for HTTP, owner question 7) and a manifest that does not parse are not this rule's business.</summary>
    [Fact]
    public void NonRelationalAndUnparseableManifests_AreSkipped()
    {
        Assert.Null(OperationKeyGuard.Check(new[] { "{}" }, """{"manifestVersion":1,"engine":"HttpApi","provider":"generic","operations":[]}"""));
        Assert.Null(OperationKeyGuard.Check(new[] { "{}" }, "not json"));
        Assert.True(OperationKeyGuard.Check(new[] { "not json" }, Manifest(Query("get_po", SqlA)))!.IsAllowed);
    }
}
