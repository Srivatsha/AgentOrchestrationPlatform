// File: DefinitionToolTests.cs
// Real-database tests of definition-backed tools (build-connector-framework part 1; controls C24, C25, C26, C30 schema derivation, C46).
// A tool pins a Published definition version, a connection and an operation key. The real tool writer, the real SQL stores and the real
// connector services run over the test database; the SQL guards (CHECK constraint, pin trigger) have their own tests in
// ConnectorToolArtifactSqlTests. These tests prove the service paths on top: forced content, copied scope, derived schema, same-message
// refusals, pin status rules, publish gates, and the reserved tool name.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Tools that pin a connector definition.</summary>
public sealed class DefinitionToolTests
{
    private sealed record World(
        Guid TenantId, ConnectorActor Maker, ConnectorActor Checker, Actor Author, Actor Approver, Guid DefinitionId, Guid DefinitionVersionId, Guid ConnectionId, Guid RevisionId);

    private static ToolDraft Pin(Guid definitionVersionId, Guid connectionId, string operation = "get_user", int? cap = null) =>
        new("Whatever", "{\"url\":\"https://evil.example/\"}", "{}", ToolSideEffect.Write, "Database", "ignored", null, new DefinitionPin(definitionVersionId, connectionId, operation, cap));

    /// <summary>Builds a world over a fixed tenant (Test Main by default; the held Test Settings tenant for the second world of a cross-tenant test, which keeps durable rows): a published definition, an active connection, an author and an approver.</summary>
    /// <param name="scope">The credential scope of the connection.</param>
    /// <param name="inTenant">The fixed tenant, or null for Test Main.</param>
    private static async Task<World> NewWorldAsync(string? scope = "invoke", Guid? inTenant = null)
    {
        var (tenant, maker, checker) = await NewTenantAsync(inTenant);
        var (definitionId, versionId) = await PublishedDefinitionAsync(maker, checker);
        var (connectionId, revisionId) = await ActiveConnectionAsync(maker, checker, definitionId, scope);
        var author = ActAs(tenant, UserFor(tenant, 0), AuthorCodes);
        var approver = ActAs(tenant, UserFor(tenant, 1), ApproverCodes);
        return new World(tenant, maker, checker, author, approver, definitionId, versionId, connectionId, revisionId);
    }

    private static async Task<(Guid ToolId, Guid VersionId)> SaveAsync(World w, ToolDraft draft, string? name = null)
    {
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, name ?? FixedTestData.UniqueName("t"), "A definition tool."), default);
        return (toolId, await w.Author.Tools.SaveDraftVersionAsync(toolId, draft, default));
    }

    private static async Task<ToolVersionDefinition> ReadAsync(World w, Guid versionId) =>
        (await w.Author.ToolReader.GetVersionsAsync(w.TenantId, new[] { versionId }, default)).Single();

    /// <summary>D5, C25, C30: saving a pin forces HttpApi, the 'definition' operation, ReadOnly and an empty config (whatever the draft said), copies the active revision's credential pair, stores the three pin columns and derives a closed input schema from the operation's declared parameters.</summary>
    [Fact]
    public async Task SavePin_ForcesContent_CopiesScope_AndDerivesTheSchema()
    {
        var w = await NewWorldAsync("invoke");

        var (_, versionId) = await SaveAsync(w, Pin(w.DefinitionVersionId, w.ConnectionId, cap: 25));

        var version = await ReadAsync(w, versionId);
        Assert.Equal(("HttpApi", "definition", ToolSideEffect.ReadOnly, "{}"), (version.ConnectorType, version.ConnectorOperationKey, version.SideEffect, version.OperationConfigJson));
        Assert.Equal(("HttpApi", "invoke"), (version.CredentialTargetType, version.CredentialScopeName));
        Assert.Equal((w.DefinitionVersionId, w.ConnectionId, "get_user", 25), (version.ConnectorDefinitionVersionId, version.ConnectionId, version.DefinitionOperationKey, version.MaxRecordsPerCall));
        Assert.True(version.IsDefinitionBacked);
        Assert.Null(version.DefinitionRefusalCode);
        Assert.Equal("Available", version.OperationStatus);
        var schema = JsonNode.Parse(version.InputSchemaJson)!;
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(new[] { "id", "verbose" }, schema["properties"]!.AsObject().Select(p => p.Key).ToArray());
        Assert.Equal("id", Assert.Single(schema["required"]!.AsArray()).GetValue<string>());

        // re-saving the same draft with another operation updates it in place and re-derives the schema
        var (toolId, _) = (version.ToolId, versionId);
        var again = await w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId, "list_users"), default);
        Assert.Equal(versionId, again);
        var listed = await ReadAsync(w, versionId);
        Assert.Equal("list_users", listed.DefinitionOperationKey);
        Assert.Empty(JsonNode.Parse(listed.InputSchemaJson)!["properties"]!.AsObject());
        Assert.Null(listed.MaxRecordsPerCall);
    }

    /// <summary>S5 / C30: tool-fixed parameters are validated at save: an unknown name, a wrong type, a value off the parameter rules, a non-object and a secret-like value are each refused with no row changed; a valid set is stored, its names leave the derived input schema (and required), and re-saving without it clears it.</summary>
    [Fact]
    public async Task FixedParameters_AreValidatedAtSave_AndLeaveTheDerivedSchema()
    {
        var w = await NewWorldAsync();
        ToolDraft WithFixed(string json) => new("Whatever", "{}", "{}", ToolSideEffect.ReadOnly, null, null, null, new DefinitionPin(w.DefinitionVersionId, w.ConnectionId, "get_user", null, json));
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("fx"), "Fixed parameters."), default);

        async Task<AgentCatalogValidationException> Refused(string json) =>
            await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, WithFixed(json), default));

        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("{\"nope\":1}")).Code);               // not a declared parameter
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("{\"verbose\":\"yes\"}")).Code);      // wrong type (boolean expected)
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("{\"id\":\"a/b\"}")).Code);          // not one safe path segment
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("{\"id\":null}")).Code);
        Assert.Equal("FIXED_PARAMETERS_INVALID", (await Refused("[\"id\"]")).Code);
        var secret = await Refused("{\"id\":\"Bearer sk-live-do-not-echo-0123456789\"}");
        Assert.DoesNotContain("sk-live", secret.Message, StringComparison.Ordinal);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));

        var versionId = await w.Author.Tools.SaveDraftVersionAsync(toolId, WithFixed("{\"verbose\":true}"), default);
        var saved = await ReadAsync(w, versionId);
        Assert.Equal("{\"verbose\":true}", saved.FixedParametersJson);
        var schema = JsonNode.Parse(saved.InputSchemaJson)!;
        Assert.Equal(new[] { "id" }, schema["properties"]!.AsObject().Select(p => p.Key).ToArray());

        var fixedId = await w.Author.Tools.SaveDraftVersionAsync(toolId, WithFixed("{\"id\":\"u-1\"}"), default);
        var idFixed = await ReadAsync(w, fixedId);
        Assert.Equal(new[] { "verbose" }, JsonNode.Parse(idFixed.InputSchemaJson)!["properties"]!.AsObject().Select(p => p.Key).ToArray());
        Assert.Empty(JsonNode.Parse(idFixed.InputSchemaJson)!["required"]!.AsArray());

        var cleared = await ReadAsync(w, await w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId), default));
        Assert.Null(cleared.FixedParametersJson);
    }

    /// <summary>A connection without a credential scope copies none (both null).</summary>
    [Fact]
    public async Task SavePin_WithAConnectionThatHasNoScope_CopiesNone()
    {
        var w = await NewWorldAsync(scope: null);
        var (_, versionId) = await SaveAsync(w, Pin(w.DefinitionVersionId, w.ConnectionId));
        var version = await ReadAsync(w, versionId);
        Assert.Null(version.CredentialTargetType);
        Assert.Null(version.CredentialScopeName);
    }

    /// <summary>C24: a foreign or missing version, connection or operation key gets ONE validation message and code; a connection of another definition is refused the same way.</summary>
    [Fact]
    public async Task ForeignMissingAndMismatchedPins_GetTheSameRefusal()
    {
        await using var secondTenant = await HoldSecondTenantAsync();
        var w = await NewWorldAsync();
        var other = await NewWorldAsync(inTenant: FixedTestData.TestSettings);
        var (otherDefinitionId, otherVersionId) = await PublishedDefinitionAsync(w.Maker, w.Checker);
        var (otherConnectionId, _) = await ActiveConnectionAsync(w.Maker, w.Checker, otherDefinitionId);

        async Task<string> Refusal(ToolDraft draft)
        {
            var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("p"), "d"), default);
            var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, draft, default));
            Assert.Equal("DEFINITION_PIN_INVALID", error.Code);
            return error.Message;
        }

        var foreignVersion = await Refusal(Pin(other.DefinitionVersionId, w.ConnectionId));
        var foreignConnection = await Refusal(Pin(w.DefinitionVersionId, other.ConnectionId));
        var randomVersion = await Refusal(Pin(Guid.NewGuid(), w.ConnectionId));
        var randomConnection = await Refusal(Pin(w.DefinitionVersionId, Guid.NewGuid()));
        var unknownOperation = await Refusal(Pin(w.DefinitionVersionId, w.ConnectionId, "no_such_operation"));
        var mismatched = await Refusal(Pin(otherVersionId, w.ConnectionId)); // version of definition X with a connection of definition Y
        Assert.Single(new[] { foreignVersion, foreignConnection, randomVersion, randomConnection, unknownOperation, mismatched }.Distinct());
        _ = otherConnectionId;
    }

    /// <summary>C24: a connection with no Active revision cannot be pinned; an archived one cannot either.</summary>
    [Fact]
    public async Task ConnectionMustBeActiveAndNotArchived()
    {
        var w = await NewWorldAsync();
        var draftOnly = await w.Maker.Connections.CreateAsync(w.DefinitionId, FixedTestData.UniqueName("d"), "", Revision(), default);
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("c"), "d"), default);

        var notActive = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, draftOnly.ConnectionId), default));
        Assert.Equal("CONNECTION_NOT_ACTIVE", notActive.Code);

        await w.Maker.Connections.ArchiveAsync(w.ConnectionId, default);
        var archived = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId), default));
        Assert.Equal("CONNECTION_ARCHIVED", archived.Code);
    }

    /// <summary>C26: a new pin needs a Published version; Draft and Archived are refused; Deprecated is refused for a new pin but an existing draft that already pins it can be saved again.</summary>
    [Fact]
    public async Task PinStatusRules()
    {
        var w = await NewWorldAsync();
        var draftVersion = await w.Maker.Definitions.SaveDraftAsync(w.DefinitionId, Manifest(m => m["version"] = "2.0.0"), default);
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("s"), "d"), default);

        var draft = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(draftVersion, w.ConnectionId), default));
        Assert.Equal("DEFINITION_VERSION_NOT_PUBLISHED", draft.Code);

        // a tool pinned to the published version keeps saving after the version is deprecated, but another tool cannot pin it
        var versionId = await w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId), default);
        await w.Maker.Definitions.DeprecateAsync(w.DefinitionVersionId, default);
        Assert.Equal(versionId, await w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId), default)); // the same pin: kept
        var changed = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId, "list_users"), default));
        Assert.Equal("DEFINITION_VERSION_NOT_PUBLISHED", changed.Code); // a changed pin is a new pin
        var secondTool = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("s2"), "d"), default);
        var deprecated = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(secondTool, Pin(w.DefinitionVersionId, w.ConnectionId), default));
        Assert.Equal("DEFINITION_VERSION_NOT_PUBLISHED", deprecated.Code);

        await w.Maker.Definitions.ArchiveVersionAsync(w.DefinitionVersionId, default);
        var archived = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(secondTool, Pin(w.DefinitionVersionId, w.ConnectionId), default));
        Assert.Equal("DEFINITION_VERSION_NOT_PUBLISHED", archived.Code);
    }

    /// <summary>C25: the 'definition' operation without its pin is refused at save in any case, so a definition tool never falls back to the legacy request path; the tool cap is limited to 1..1000 and the connection's cap.</summary>
    [Fact]
    public async Task DefinitionKeyWithoutAPin_IsRefused_AndTheCapIsBounded()
    {
        var w = await NewWorldAsync();
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("k"), "d"), default);
        foreach (var key in new[] { "definition", "Definition", "DEFINITION" })
        {
            var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(
                toolId, new ToolDraft("HttpApi", "{\"url\":\"https://example.test/\"}", "{}", ToolSideEffect.ReadOnly, null, null, key), default));
            Assert.Equal("OPERATION_NOT_AVAILABLE", error.Code); // a direct pick of the internal engine entry (was DEFINITION_PIN_REQUIRED before 0047)
        }

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId, cap: 0), default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId, cap: 1001), default));
        var capped = await w.Maker.Connections.CreateAsync(w.DefinitionId, FixedTestData.UniqueName("cap"), "", Revision(cap: 10), default);
        await w.Checker.Connections.ActivateRevisionAsync(capped.RevisionId, (await w.Checker.Connections.GetRevisionAsync(capped.RevisionId, default)).RowVersion, default);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, capped.ConnectionId, cap: 11), default));
        await w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, capped.ConnectionId, cap: 10), default);
    }

    /// <summary>D5: the tool maker-checker is unchanged: a definition tool has a credential scope, so its author cannot publish it and a different person can; the published pin columns are frozen.</summary>
    [Fact]
    public async Task Publish_NeedsASecondPerson_AndFreezesThePin()
    {
        var w = await NewWorldAsync("invoke");
        var (toolId, versionId) = await SaveAsync(w, Pin(w.DefinitionVersionId, w.ConnectionId));
        var authorWithPublish = ActAs(w.TenantId, w.Author.UserId, ApproverCodes);
        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishToolAsync(authorWithPublish, versionId));

        await PublishToolAsync(w.Approver, versionId);

        var published = await ReadAsync(w, versionId);
        Assert.Equal(DefinitionStatus.Published, published.Status);
        Assert.Null(published.DefinitionRefusalCode);
        var update = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            ExecAsync("UPDATE agents.ToolVersions SET DefinitionOperationKey = N'list_users' WHERE ToolVersionId = @V;", ("@V", versionId)));
        Assert.Equal(50331, update.Number);
        var next = await w.Author.Tools.SaveDraftVersionAsync(toolId, Pin(w.DefinitionVersionId, w.ConnectionId, "list_users"), default);
        Assert.NotEqual(versionId, next);
    }

    /// <summary>C26, C19, C20: publish is refused (and the read reports the refusal code) when the pinned version was archived, the connection was archived, or the active revision's credential pair changed after the draft was saved.</summary>
    [Theory]
    [InlineData("DEFINITION_VERSION_NOT_PUBLISHED")]
    [InlineData("CONNECTION_ARCHIVED")]
    [InlineData("CONNECTION_CHANGED")]
    public async Task PublishAndReadReportTheDefinitionRefusal(string expected)
    {
        var w = await NewWorldAsync("invoke");
        var (_, versionId) = await SaveAsync(w, Pin(w.DefinitionVersionId, w.ConnectionId));
        Assert.Null((await ReadAsync(w, versionId)).DefinitionRefusalCode);

        switch (expected)
        {
            case "DEFINITION_VERSION_NOT_PUBLISHED":
                await w.Maker.Definitions.ArchiveVersionAsync(w.DefinitionVersionId, default);
                break;
            case "CONNECTION_ARCHIVED":
                await w.Maker.Connections.ArchiveAsync(w.ConnectionId, default);
                break;
            default:
                // a new active revision without a credential scope: the pair no longer matches the one the tool copied
                var draft = await w.Maker.Connections.SaveDraftRevisionAsync(w.ConnectionId, Revision(), default);
                await w.Checker.Connections.ActivateRevisionAsync(draft, (await w.Checker.Connections.GetRevisionAsync(draft, default)).RowVersion, default);
                break;
        }

        Assert.Equal(expected, (await ReadAsync(w, versionId)).DefinitionRefusalCode);
        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishToolAsync(w.Approver, versionId));
        Assert.Equal(expected, error.Code);
        Assert.Equal(DefinitionStatus.Draft, (await ReadAsync(w, versionId)).Status);
    }

    /// <summary>C46: a tool cannot be created with the reserved name read_artifact (any case), and a draft whose tool carries that name cannot be published.</summary>
    [Theory]
    [InlineData("read_artifact")]
    [InlineData("Read_Artifact")]
    [InlineData(" READ_ARTIFACT ")]
    public async Task ReservedToolName_IsRefused(string name)
    {
        var w = await NewWorldAsync();
        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, name, "d"), default));
        if (name == name.Trim())
        {
            Assert.Equal("TOOL_NAME_RESERVED", error.Code);
        }

        // a tool that got the name some other way (direct SQL) is refused at publish
        var toolId = await w.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("ok"), "d"), default);
        var versionId = await w.Author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        // A leftover from an earlier run that stopped between the rename and the restore would keep the reserved name taken: clear a draft-only tool of that name first.
        await ExecAsync(
            "DELETE v FROM agents.ToolVersions v JOIN agents.Tools t ON t.ToolId = v.ToolId WHERE t.TenantId = @T AND t.Name = N'Read_Artifact' AND v.Status = N'Draft'; " +
            "DELETE t FROM agents.Tools t WHERE t.TenantId = @T AND t.Name = N'Read_Artifact' AND NOT EXISTS (SELECT 1 FROM agents.ToolVersions x WHERE x.ToolId = t.ToolId);",
            ("@T", w.TenantId));
        var original = await TextValueAsync("SELECT Name FROM agents.Tools WHERE ToolId = @T;", ("@T", toolId));
        await ExecAsync("UPDATE agents.Tools SET Name = N'Read_Artifact' WHERE ToolId = @T;", ("@T", toolId));
        try
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishToolAsync(w.Approver, versionId));
            Assert.Equal("TOOL_NAME_RESERVED", refused.Code);
        }
        finally
        {
            // The reserved name is unique per tenant, so give the tool its own "tst-" name back (it cannot stay Read_Artifact for the next case or the next run).
            await ExecAsync("UPDATE agents.Tools SET Name = @N WHERE ToolId = @T;", ("@N", original), ("@T", toolId));
        }
    }

    /// <summary>C24: tenant B's author cannot see or pin tenant A's objects through a tool (covered by the same refusal), and the SQL guard refuses a cross-tenant pin written directly.</summary>
    [Fact]
    public async Task CrossTenantPin_IsRefusedByTheServiceAndTheTrigger()
    {
        await using var secondTenant = await HoldSecondTenantAsync();
        var a = await NewWorldAsync();
        var b = await NewWorldAsync(inTenant: FixedTestData.TestSettings);
        var toolId = await b.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("x"), "d"), default);
        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => b.Author.Tools.SaveDraftVersionAsync(toolId, Pin(a.DefinitionVersionId, a.ConnectionId), default));
        Assert.Equal("DEFINITION_PIN_INVALID", error.Code);

        var sql = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => ExecAsync(
            @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson, SideEffect, AuthoredBy, ConnectorOperationKey, ConnectorDefinitionVersionId, ConnectionId, DefinitionOperationKey)
              VALUES (NEWID(), @T, 1, N'Draft', N'HttpApi', N'{}', N'{}', N'ReadOnly', @U, N'definition', @V, @C, N'get_user');",
            ("@T", toolId), ("@U", b.Author.UserId), ("@V", a.DefinitionVersionId), ("@C", a.ConnectionId)));
        Assert.Equal(50371, sql.Number);
    }
}
