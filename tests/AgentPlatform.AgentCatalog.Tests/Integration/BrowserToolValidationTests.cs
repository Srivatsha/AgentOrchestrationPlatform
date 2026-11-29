// File: BrowserToolValidationTests.cs
// build-browser-engine part 2, against the REAL definition, connection and tool services over the migrated test database (nothing but the ambient caller is faked):
//   * the usable path (BE-C01): a Browser definition, a Browser connection (start URL, outbound hosts, session mode, downloads, evidence settings, a scope of target type Browser)
//     activated through maker-checker, a browser tool saved, published and pinned to it, with the derived closed input schema and the connection's credential pair copied;
//   * BE-C01 ToolWithoutConnectionRefusedAtSaveAndPublish: an Available browser operation with no pinned connection is refused with the same answer as a missing connection;
//   * BE-C18 SecureTextRefMustNameAUsableCredentialAsset / ProjectToolReachesItsProjectAndSharedAssetsOnly / PublishRechecksTheCredentialAsset (deliverable 4): a secure reference
//     is accepted only fixed, only on type_into, only as a Credential asset of the tool's project or the shared assets that points at the connection's credential;
//   * BE-C28: no other operation accepts a secure reference; BE-C29 LiteralSecretsRefused: literal secrets, a JWT-shaped value and URL user information are refused;
//   * the HttpApi pin rules of migration 0045 are not weakened by migration 0054;
//   * connection validation: the Browser parameter rules and the Browser credential target type.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Browser connections and browser tools through the real catalog services.</summary>
public sealed class BrowserToolValidationTests : SettingsTenantTests
{
    /// <summary>The no-scope test builds a second world with its own Credential assets, so the class holds Test Isolation too (asset names are unique per tenant and project).</summary>
    protected override bool WithOther => true;

    private const string Scope = "portal-login";

    private sealed record World(Guid TenantId, ConnectorActor Maker, ConnectorActor Checker, Actor Author, Actor Approver, Guid DefinitionId, Guid DefinitionVersionId, Guid ConnectionId, Guid RevisionId);

    /// <summary>Builds a Browser connection revision (start URL, parameters, optional Browser scope).</summary>
    private static ConnectionRevisionContent Content(string? scope = Scope, string parameters = "{\"outboundHosts\":[\"cdn.example.test\"],\"sessionMode\":\"perRun\",\"acceptDownloads\":false,\"screenshotOnFailure\":true,\"trace\":false}") =>
        new("https://" + AllowedHost + "/start", parameters, scope is null ? null : "Browser", scope, null);

    /// <summary>Takes a held fixed tenant with a published Browser definition and an active Browser connection (maker-checker), plus an author and an approver.</summary>
    private static async Task<World> NewWorldAsync(string? scope = Scope, Guid? inTenant = null)
    {
        await ConnectorCatalogTestSeed.EnsureBrowserOperationsAvailableAsync(ConnectionString);
        var (tenant, maker, checker) = await NewTenantAsync(inTenant ?? HeldTenant);
        var created = await maker.Definitions.CreateAsync(new NewDefinition(NewKey(), BrowserDefinitionRules.EngineType, BrowserDefinitionRules.Provider, "Portal browser", "Test", "generic"), BrowserDefinitionRules.Manifest("Portal browser"), default);
        await checker.Definitions.PublishAsync(created.DefinitionVersionId, await TokenAsync(checker, created.DefinitionVersionId), default);
        var connection = await maker.Connections.CreateAsync(created.DefinitionId, FixedTestData.UniqueName("browser"), "A browser connection", Content(scope), default);
        var revision = await checker.Connections.GetRevisionAsync(connection.RevisionId, default);
        await checker.Connections.ActivateRevisionAsync(connection.RevisionId, revision.RowVersion, default);
        var author = ActAs(tenant, UserFor(tenant, 0), AuthorCodes);
        var approver = ActAs(tenant, UserFor(tenant, 1), ApproverCodes);
        return new World(tenant, maker, checker, author, approver, created.DefinitionId, created.DefinitionVersionId, connection.ConnectionId, connection.RevisionId);
    }

    /// <summary>Builds a browser tool draft that pins the connection to an operation with optional fixed parameters.</summary>
    private static ToolDraft Browser(World w, string key, string? fixedJson = null) =>
        new("BrowserAutomation", "{}", "{}", ToolSideEffect.Write, null, null, key, new DefinitionPin(w.DefinitionVersionId, w.ConnectionId, key, null, fixedJson));

    /// <summary>Creates a tool and saves the draft as the author.</summary>
    private static async Task<(Guid ToolId, Guid VersionId)> SaveAsync(World w, ToolDraft draft)
    {
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("bt"), "A browser tool."), default);
        return (toolId, await w.Author.Tools.SaveDraftVersionAsync(toolId, draft, default));
    }

    /// <summary>Reads one tool version through the real reader.</summary>
    private static async Task<ToolVersionDefinition> ReadAsync(World w, Guid versionId) =>
        (await w.Author.ToolReader.GetVersionsAsync(w.TenantId, new[] { versionId }, default)).Single();

    /// <summary>BE-C01 usable path: definition, connection (maker-checker), tool save, publish and pin; the content is forced and the credential pair copied.</summary>
    [Fact]
    public async Task BrowserConnectionAndToolCanBeCreatedPublishedAndPinned()
    {
        var w = await NewWorldAsync();

        var (_, versionId) = await SaveAsync(w, Browser(w, "click", "{\"target\":{\"strictSelector\":\"#go\"}}"));

        var version = await ReadAsync(w, versionId);
        Assert.Equal(("BrowserAutomation", "click", ToolSideEffect.Write, "{}"), (version.ConnectorType, version.ConnectorOperationKey, version.SideEffect, version.OperationConfigJson));
        Assert.Equal(("Browser", Scope), (version.CredentialTargetType, version.CredentialScopeName));
        Assert.Equal((w.DefinitionVersionId, w.ConnectionId, "click"), (version.ConnectorDefinitionVersionId, version.ConnectionId, version.DefinitionOperationKey));
        Assert.True(version.IsDefinitionBacked);
        Assert.Null(version.DefinitionRefusalCode);
        Assert.Equal("Available", version.OperationStatus);
        var schema = JsonNode.Parse(version.InputSchemaJson)!;
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());

        await w.Approver.Tools.PublishVersionAsync(versionId, version.RowVersion, default);
        Assert.Equal(DefinitionStatus.Published, (await ReadAsync(w, versionId)).Status);
    }

    /// <summary>BE-C01: a browser operation with a runtime and no pinned connection is refused at save and at publish with the answer a missing connection gets.</summary>
    [Fact]
    public async Task ToolWithoutConnectionRefusedAtSaveAndPublish()
    {
        var w = await NewWorldAsync();
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("bt"), "No pin."), default);

        var onSave = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            w.Author.Tools.SaveDraftVersionAsync(toolId, new ToolDraft("BrowserAutomation", "{}", "{}", ToolSideEffect.Write, null, null, "click"), default));
        Assert.Equal("DEFINITION_PIN_INVALID", onSave.Code);
        var missing = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            w.Author.Tools.SaveDraftVersionAsync(toolId, new ToolDraft("BrowserAutomation", "{}", "{}", ToolSideEffect.Write, null, null, "click", new DefinitionPin(Guid.NewGuid(), Guid.NewGuid(), "click", null)), default));
        Assert.Equal(onSave.Code, missing.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));

        var versionId = await w.Author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        await ExecAsync("UPDATE agents.ToolVersions SET ConnectorType = 'BrowserAutomation', ConnectorOperationKey = 'click' WHERE ToolVersionId = @V;", ("@V", versionId));
        var reviewed = await ReadAsync(w, versionId);
        var onPublish = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Approver.Tools.PublishVersionAsync(versionId, reviewed.RowVersion, default));
        Assert.Equal(onSave.Code, onPublish.Code);
        Assert.Equal(DefinitionStatus.Draft, (await ReadAsync(w, versionId)).Status);
    }

    /// <summary>Inserts a Credential asset row (a pointer to a vault scope, never a secret); <paramref name="projectId"/> null is a shared (tenant) asset.</summary>
    private static Task CredentialAssetAsync(Guid tenantId, Guid? projectId, string name, string targetType = "Browser", string scope = Scope) =>
        ExecAsync(
            "INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@T, @P, @N, 5, @TT, @S);",
            ("@T", tenantId), ("@P", projectId), ("@N", name), ("@TT", targetType), ("@S", scope));

    /// <summary>BE-C18 and BE-C28 (asset model, build-destination-simplification deliverable 4): a secure reference is accepted only fixed, only on type_into, and only as a Credential
    /// asset that exists in the tool's project or the shared assets, is Credential-typed and points at the connection's credential pair; the retired scope shape is
    /// SECURE_TEXT_ASSET_REQUIRED; the model loses text and the reference.</summary>
    [Fact]
    public async Task SecureTextRefMustNameAUsableCredentialAsset()
    {
        var w = await NewWorldAsync();
        await CredentialAssetAsync(w.TenantId, null, "Portal login");
        await CredentialAssetAsync(w.TenantId, null, "Other scope login", scope: "another-scope");
        await ExecAsync("INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, TextValue) VALUES (@T, NULL, N'Plain text', 1, N'not a credential');", ("@T", w.TenantId));
        var otherProject = await CreateProjectAsync(w.TenantId, UserFor(w.TenantId, 6));
        await CredentialAssetAsync(w.TenantId, otherProject, "Project login");
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("bt"), "Secure text."), default);

        async Task<AgentCatalogValidationException> Refused(string key, string fixedJson) =>
            await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Browser(w, key, fixedJson), default));

        Assert.Equal("SECURE_TEXT_ASSET_REQUIRED", (await Refused("type_into", "{\"secureTextRef\":{\"credentialScope\":\"" + Scope + "\",\"field\":\"password\"}}")).Code); // the retired shape: pick a Credential asset
        Assert.Contains("Credential asset", (await Refused("type_into", "{\"secureTextRef\":{\"credentialScope\":\"" + Scope + "\"}}")).Message, StringComparison.Ordinal);
        Assert.Equal("SECURE_TEXT_ASSET_REQUIRED", (await Refused("type_into", "{\"secureTextRef\":{\"field\":\"password\"}}")).Code);
        Assert.Equal("SECURE_TEXT_SCOPE_MISMATCH", (await Refused("type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Other scope login\"}}")).Code);
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND", (await Refused("type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Missing login\"}}")).Code);
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND", (await Refused("type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Plain text\"}}")).Code);   // not a Credential asset: the same answer
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND", (await Refused("type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Project login\"}}")).Code); // another project's asset: the same answer
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("set_text", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\"}}")).Code);   // BE-C28: set_text declares no secure reference
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("click", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\"}}")).Code);
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("type_into", "{\"secureTextRef\":\"Portal login\"}")).Code);                       // a bare string is not a reference object
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\",\"field\":\"token\"}}")).Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));

        var versionId = await w.Author.Tools.SaveDraftVersionAsync(toolId, Browser(w, "type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\",\"field\":\"password\"},\"target\":{\"strictSelector\":\"#pw\"}}"), default);
        var saved = await ReadAsync(w, versionId);
        var properties = JsonNode.Parse(saved.InputSchemaJson)!["properties"]!.AsObject().Select(p => p.Key).ToArray();
        Assert.DoesNotContain("secureTextRef", properties);
        Assert.DoesNotContain("text", properties);
        await w.Approver.Tools.PublishVersionAsync(versionId, saved.RowVersion, default);
        Assert.Equal(DefinitionStatus.Published, (await ReadAsync(w, versionId)).Status);

        // a connection with no scope cannot back a secure reference
        var noScope = await NewWorldAsync(scope: null, inTenant: HeldOtherTenant);
        await CredentialAssetAsync(noScope.TenantId, null, "Portal login");
        var tool2 = await noScope.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("bt"), "No scope."), default);
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            noScope.Author.Tools.SaveDraftVersionAsync(tool2, Browser(noScope, "type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\"}}"), default));
        Assert.Equal("SECURE_TEXT_SCOPE_MISMATCH", refused.Code);
    }

    /// <summary>Deliverable 4: a project tool reaches its own project's Credential asset (which wins over a shared one of the same name) and the shared ones, never another project's.</summary>
    [Fact]
    public async Task ProjectToolReachesItsProjectAndSharedAssetsOnly()
    {
        var w = await NewWorldAsync();
        var owner = HeldUser(6);
        var (projectA, projectB) = (await CreateProjectAsync(w.TenantId, owner), await CreateProjectAsync(w.TenantId, owner));
        await CredentialAssetAsync(w.TenantId, null, "Shared login");
        await CredentialAssetAsync(w.TenantId, projectA, "A login");
        await CredentialAssetAsync(w.TenantId, projectB, "B login");
        await CredentialAssetAsync(w.TenantId, null, "Overridden login", scope: "another-scope"); // the shared row would be refused ...
        await CredentialAssetAsync(w.TenantId, projectA, "Overridden login");                     // ... but project A's row of the same name wins

        async Task<string?> SaveCode(Guid? project, string asset)
        {
            var tool = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(project, FixedTestData.UniqueName("bt"), "Project tool."), default);
            try
            {
                await w.Author.Tools.SaveDraftVersionAsync(tool, Browser(w, "type_into", "{\"secureTextRef\":{\"credentialAsset\":\"" + asset + "\"}}"), default);
                return null;
            }
            catch (AgentCatalogValidationException ex)
            {
                return ex.Code;
            }
        }

        Assert.Null(await SaveCode(projectA, "A login"));
        Assert.Null(await SaveCode(projectA, "Shared login"));
        Assert.Null(await SaveCode(projectA, "Overridden login"));
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND", await SaveCode(projectA, "B login"));
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND", await SaveCode(null, "A login")); // a tenant-wide tool reaches shared assets only
        Assert.Equal("SECURE_TEXT_SCOPE_MISMATCH", await SaveCode(projectB, "Overridden login")); // project B sees only the shared row
    }

    /// <summary>Deliverable 4: the asset is checked again under the publish lock: a draft whose Credential asset was deleted or repointed after the save does not publish.</summary>
    [Fact]
    public async Task PublishRechecksTheCredentialAsset()
    {
        var w = await NewWorldAsync();
        await CredentialAssetAsync(w.TenantId, null, "Portal login");
        var (_, versionId) = await SaveAsync(w, Browser(w, "type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\"}}"));

        await ExecAsync("UPDATE assets.Assets SET CredentialScopeName = N'another-scope' WHERE TenantId = @T AND Name = N'Portal login';", ("@T", w.TenantId));
        var repointed = await Assert.ThrowsAsync<AgentCatalogValidationException>(async () => await w.Approver.Tools.PublishVersionAsync(versionId, (await ReadAsync(w, versionId)).RowVersion, default));
        Assert.Equal("SECURE_TEXT_SCOPE_MISMATCH", repointed.Code);

        await ExecAsync("DELETE FROM assets.Assets WHERE TenantId = @T AND Name = N'Portal login';", ("@T", w.TenantId));
        var deleted = await Assert.ThrowsAsync<AgentCatalogValidationException>(async () => await w.Approver.Tools.PublishVersionAsync(versionId, (await ReadAsync(w, versionId)).RowVersion, default));
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND", deleted.Code);
        Assert.Equal(DefinitionStatus.Draft, (await ReadAsync(w, versionId)).Status);

        // a stored draft that still names a scope (written before this change) never publishes: "pick a Credential asset"
        await ExecAsync("UPDATE agents.ToolVersions SET FixedParametersJson = N'{\"secureTextRef\":{\"credentialScope\":\"" + Scope + "\"}}' WHERE ToolVersionId = @V;", ("@V", versionId));
        var legacy = await Assert.ThrowsAsync<AgentCatalogValidationException>(async () => await w.Approver.Tools.PublishVersionAsync(versionId, (await ReadAsync(w, versionId)).RowVersion, default));
        Assert.Equal("SECURE_TEXT_ASSET_REQUIRED", legacy.Code);
    }


    /// <summary>BE-C29: literal secrets in fixed parameters, a JWT-shaped value and URL user information are refused; the message never echoes the value.</summary>
    [Fact]
    public async Task LiteralSecretsRefused()
    {
        var w = await NewWorldAsync();
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("bt"), "Literal secrets."), default);

        async Task<AgentCatalogValidationException> Refused(string key, string fixedJson) =>
            await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Browser(w, key, fixedJson), default));

        var literal = await Refused("set_text", "{\"text\":\"password=Hunter2-NeverEchoThis-99\"}");
        Assert.DoesNotContain("Hunter2", literal.Message, StringComparison.Ordinal);
        var jwt = await Refused("set_text", "{\"text\":\"eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U\"}");
        Assert.DoesNotContain("eyJ", jwt.Message, StringComparison.Ordinal);
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("navigate_to_url", "{\"url\":\"https://u:p@" + AllowedHost + "/\"}")).Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));
    }

    /// <summary>Migration 0054 adds a branch for BrowserAutomation only: an HttpApi row that pins a connection still needs the key definition, and a browser row cannot carry a config or the key definition.</summary>
    [Fact]
    public async Task HttpApiPinRulesAreNotWeakened()
    {
        var w = await NewWorldAsync();
        var (toolId, versionId) = await SaveAsync(w, Browser(w, "click"));
        var other = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("bt"), "HttpApi row."), default);
        var draft = await w.Author.Tools.SaveDraftVersionAsync(other, ToolDraft(), default);

        // an HttpApi row with the pin columns and a browser operation key is refused by the CHECK (547)
        var http = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE agents.ToolVersions SET ConnectorDefinitionVersionId = @D, ConnectionId = @C, DefinitionOperationKey = 'click', ConnectorOperationKey = 'click' WHERE ToolVersionId = @V;",
            ("@D", w.DefinitionVersionId), ("@C", w.ConnectionId), ("@V", draft)));
        Assert.Equal(547, http.Number);

        // a browser row with a non-empty config is refused
        var config = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE agents.ToolVersions SET OperationConfigJson = N'{\"url\":\"https://evil.example/\"}' WHERE ToolVersionId = @V;", ("@V", versionId)));
        Assert.Equal(547, config.Number);

        // a browser row cannot take the internal HttpApi key
        var key = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE agents.ToolVersions SET ConnectorOperationKey = 'definition', DefinitionOperationKey = 'definition' WHERE ToolVersionId = @V;", ("@V", versionId)));
        Assert.True(key.Number is 547 or 50332);
        Assert.NotEqual(Guid.Empty, toolId);
    }

    /// <summary>Connection validation (BE-C32): unknown keys, a wildcard host, a wrong type and the HttpApi target type are refused; evidence settings are accepted.</summary>
    [Fact]
    public async Task BrowserConnectionParametersAndTargetTypeAreValidated()
    {
        var w = await NewWorldAsync();

        async Task<AgentCatalogValidationException> Refused(ConnectionRevisionContent content) =>
            await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Maker.Connections.SaveDraftRevisionAsync(w.ConnectionId, content, default));

        Assert.Contains((await Refused(Content(parameters: "{\"unknown\":1}"))).Details!, d => d.Code is "PARAMETER_UNKNOWN");
        Assert.Contains((await Refused(Content(parameters: "{\"outboundHosts\":[\"*.example.test\"]}"))).Details!, d => d.Code == "PARAMETER_HOST");
        Assert.Contains((await Refused(Content(parameters: "{\"outboundHosts\":[\"https://x.example.test/\"]}"))).Details!, d => d.Code == "PARAMETER_HOST");
        Assert.Contains((await Refused(Content(parameters: "{\"sessionMode\":\"forever\"}"))).Details!, d => d.Code is "PARAMETER_ENUM");
        Assert.Contains((await Refused(Content(parameters: "{\"trace\":\"yes\"}"))).Details!, d => d.Code is "PARAMETER_TYPE");
        var wrongTarget = await Refused(new ConnectionRevisionContent("https://" + AllowedHost + "/start", "{}", "HttpApi", Scope, null));
        Assert.Contains(wrongTarget.Details!, d => d.Code == "CREDENTIAL_TARGET_INVALID");

        var draft = await w.Maker.Connections.SaveDraftRevisionAsync(w.ConnectionId, Content(parameters: "{\"outboundHosts\":[\"cdn.example.test\",\".static.example.test\"],\"sessionMode\":\"perNode\",\"acceptDownloads\":true,\"screenshotOnFailure\":true,\"screenshotPerStep\":true,\"trace\":true}"), default);
        Assert.NotEqual(Guid.Empty, draft);
    }
}
