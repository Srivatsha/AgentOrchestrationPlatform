// File: ConnectionWizardTransactionTests.cs
// Control W17 of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.5 points 1 to 3), over the REAL wizard service and the REAL SQL stores:
//   * one save creates the owned definition, its Draft version, the connection and its Draft revision TOGETHER, the definition owned by exactly that connection, the manifest built
//     by the type's registration and checked by the shared validator;
//   * a failure leaves NOTHING: a name that is already taken after the definition was inserted rolls the definition back too;
//   * a legacy definition (not owned by the connection) is never edited from the wizard (409 DEFINITION_NOT_OWNED) and stays exactly as it was;
//   * a type whose engine is not registered cannot be saved (400 CONNECTION_TYPE_NOT_AVAILABLE) and nothing is written.
// Contributors are recorded by the migration's trigger on every save of the Draft revision, and a second save updates the one Draft (no extra rows).

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The wizard's one-transaction save.</summary>
public sealed class ConnectionWizardTransactionTests : SettingsTenantTests
{
    /// <summary>W17: one save creates definition, Draft version and Draft revision together; the definition is owned by the connection; the manifest holds the ticked operations and the connection is not usable.</summary>
    [Fact]
    public async Task CreatesDefinitionVersionRevisionTogether()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var request = Save(operations: new[] { Operation("list_vendors", "/vendors"), Operation("get_vendor", "/vendors/{id}") }, scope: "invoke");

        var saved = await maker.Wizard.SaveDraftAsync(request, default);

        Assert.True(saved.Created);
        Assert.NotNull(saved.DefinitionVersionId);
        var owner = await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D AND TenantId = @T AND OwnerConnectionId = @C AND EngineType = N'HttpApi';", ("@D", saved.DefinitionId), ("@T", tenant), ("@C", saved.ConnectionId));
        Assert.Equal(1, owner);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", saved.DefinitionVersionId)));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        var manifest = (await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson;
        Assert.Equal(new[] { "get_vendor", "list_vendors" }, OperationsOf(manifest).Keys.OrderBy(k => k).ToArray());
        var detail = await maker.Connections.GetAsync(saved.ConnectionId, default);
        Assert.Null(detail.Connection.ActiveRevisionId);
        Assert.True(detail.Connection.DefinitionOwned);
        Assert.Equal(("HttpApi", "invoke"), (detail.Revisions.Single().CredentialTargetType, detail.Revisions.Single().CredentialScopeName));
    }

    /// <summary>W17: a failure part-way leaves nothing: the second save reuses a taken name, so the connection insert fails AFTER the definition and version were inserted, and the whole save rolls back.</summary>
    [Fact]
    public async Task FailureLeavesNothing()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var name = FixedTestData.UniqueName("dup");
        await maker.Wizard.SaveDraftAsync(Save(name), default);
        Assert.Equal(1, await DefinitionCountAsync(tenant, name));
        var versionsBefore = await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE TenantId = @T;", ("@T", tenant));

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Wizard.SaveDraftAsync(Save(name), default));

        Assert.Equal(1, await DefinitionCountAsync(tenant, name));
        Assert.Equal(versionsBefore, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE TenantId = @T;", ("@T", tenant)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.Connections WHERE TenantId = @T AND Name = @N;", ("@T", tenant), ("@N", name)));
    }

    /// <summary>W17: an invalid manifest or content (a base URL refused by a fixed protection: a cloud metadata address) is refused with its coded 400 and nothing is written.</summary>
    [Fact]
    public async Task InvalidContent_WritesNothing()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var name = FixedTestData.UniqueName("bad");

        var url = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(Save(name, baseUrl: "https://169.254.169.254/v1"), default));
        var write = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(Save(name, operations: new[] { Operation("post_it", "/x", "POST") }), default));

        Assert.Equal("CONNECTION_INVALID", url.Code);
        Assert.Equal("MANIFEST_INVALID", write.Code);
        Assert.Equal(0, await DefinitionCountAsync(tenant, name));
    }

    /// <summary>W17: a LEGACY definition (created through the definition routes, not owned) is refused with 409 DEFINITION_NOT_OWNED and stays exactly as it was.</summary>
    [Fact]
    public async Task LegacyDefinition_NotOwned_409()
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var created = await maker.Definitions.CreateAsync(new AgentPlatform.AgentCatalog.Application.Connectors.NewDefinition(FixedTestData.UniqueName("legacy"), "HttpApi", "generic", "Legacy", "d", "http"), AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport.Manifest(), default);
        await checker.Definitions.PublishAsync(created.DefinitionVersionId, (await checker.Definitions.GetVersionAsync(created.DefinitionVersionId, default)).RowVersion, default);
        var legacy = await maker.Connections.CreateAsync(created.DefinitionId, FixedTestData.UniqueName("legacy-conn"), "d", AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport.Revision(), default);
        var versionsBefore = await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;", ("@D", created.DefinitionId));

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Wizard.SaveDraftAsync(Save("renamed-legacy", legacy.ConnectionId), default));

        Assert.Equal("DEFINITION_NOT_OWNED", refused.Code);
        Assert.Equal(versionsBefore, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;", ("@D", created.DefinitionId)));
        Assert.Equal("Legacy", await TextAsync("SELECT DisplayName FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", ("@D", created.DefinitionId)));
        Assert.Null(await TextAsync("SELECT CONVERT(NVARCHAR(40), OwnerConnectionId) FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", ("@D", created.DefinitionId)));
        var submit = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Approvals.SubmitAsync(legacy.ConnectionId, default));
        Assert.Equal("DEFINITION_NOT_OWNED", submit.Code);
    }

    /// <summary>W17 / W21: "coming soon" and unknown types cannot be saved (400 CONNECTION_TYPE_NOT_AVAILABLE) and nothing is written.</summary>
    [Theory]
    [InlineData("sql-server")]
    [InlineData("postgresql")]
    [InlineData("mcp")]
    [InlineData("no-such-type")]
    public async Task UnregisteredEngine_Refused(string typeKey)
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var name = FixedTestData.UniqueName("soon");

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(Save(name) with { TypeKey = typeKey }, default));

        Assert.Equal("CONNECTION_TYPE_NOT_AVAILABLE", refused.Code);
        Assert.Equal(0, await DefinitionCountAsync(tenant, name));
    }

    /// <summary>A second save updates the SAME Draft revision and Draft version (no extra rows), a second person's save is recorded as a contributor, and a change of operations lands in the manifest.</summary>
    [Fact]
    public async Task SecondSave_UpdatesTheDraft_AndRecordsContributors()
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        var again = await checker.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("renamed"), operations: new[] { Operation("only_one", "/one") }), default);

        Assert.False(again.Created);
        Assert.Equal((saved.RevisionId, saved.DefinitionVersionId), (again.RevisionId, again.DefinitionVersionId));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;", ("@D", saved.DefinitionId)));
        Assert.Equal(new[] { "only_one" }, OperationsOf((await maker.Definitions.GetVersionAsync(again.DefinitionVersionId!.Value, default)).ManifestJson).Keys.ToArray());
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionDraftContributors WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal(again.ConnectionId, saved.ConnectionId);
    }

    /// <summary>A save of a connection of another tenant is the same not-found as a missing one.</summary>
    [Fact]
    public async Task ForeignConnection_IsNotFound()
    {
        var (_, maker, _) = await NewTenantAsync(FixedTestData.AcmeCorp);
        var (_, other, _) = await NewTenantAsync(HeldTenant);
        var theirs = await other.Wizard.SaveDraftAsync(Save(), default);

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Wizard.SaveDraftAsync(Save(connectionId: theirs.ConnectionId), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Wizard.SaveDraftAsync(Save(connectionId: Guid.NewGuid()), default));
    }
}
