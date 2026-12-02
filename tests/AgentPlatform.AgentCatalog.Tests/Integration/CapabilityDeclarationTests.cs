// File: CapabilityDeclarationTests.cs
// build-capabilities-17a. Real-database tests of capability declarations on agent versions (migrations 0082 and 0083), with the real SQL stores and services:
//   * Capability list as data (owner, 2026-12-02): the list, the operations, their Read/Write class, descriptions and secure-text support come from ref.CapabilityCodes and ref.CapabilityOperations
//     through the real cached reader (tests read the seeded rows and never insert or change a ref row); every connector-backed operation exists in connectors.ConnectorOperations and is Available
//     (calculate has no connector rows, by design). The cases that need a changed list (a disabled operation, a row with no adapter, a different Write class) use a test double at the reader seam
//     only (StubCatalog); the real SQL path keeps its own tests.
//   * Validation: wrong tenant, inactive connection, wrong engine, unknown operation, an operation the catalog marks not Available, two declarations of one capability, a connection on calculate,
//     missing connection, secure-text rules.
//   * Maker-checker: a declared write operation (or secure text) needs a second person to publish; the author is refused; a read-only declaration is unchanged.
//   * Immutability and the other triggers, by raw SQL that bypasses the services: published rows cannot change, tenant mismatch, connection presence, engine, maker-checker in SQL, one row per capability.
//   * Round trip through the writer and the reader, replace on re-save.
// Fixed test data only: Test Main for the rows that get published, Acme Corp as the foreign tenant (only an unpublished draft lives there; the foreign CONNECTION lives in Test Main so Acme keeps no rows).

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Capability declaration tests; see the file header.</summary>
public sealed class CapabilityDeclarationTests
{
    private static readonly string[] BrowserRead = { "open_browser", "navigate_to_url", "get_text", "extract_table" };

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Arrange helpers
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A world in Test Main: an author, a different checker, and the services of each.</summary>
    private sealed record World(Guid TenantId, Actor Author, Actor Checker);

    /// <summary>Builds a Test Main world with an author who holds manage and publish, and a different person who may publish.</summary>
    /// <returns>The world.</returns>
    private static async Task<World> NewWorldAsync()
    {
        var tenant = await MainTenantAsync();
        return new World(tenant, ActAs(tenant, FixedUser(6), AdminCodes), ActAs(tenant, FixedUser(7), ApproverCodes));
    }

    /// <summary>Inserts a definition of the given engine, a connection, and (when asked) one Active revision, all with unique "tst-" names.</summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="engine">The definition's engine type (Browser, Relational, HttpApi).</param>
    /// <param name="provider">The provider.</param>
    /// <param name="activate">True to give the connection an Active revision; false leaves it without one (not active).</param>
    /// <param name="pair">An optional credential pair for the active revision (target type, scope name).</param>
    /// <returns>The connection id.</returns>
    /// <remarks>Steps: 1. Insert the definition. 2. Insert the connection. 3. Insert a Draft revision (with the pair), activate it by a different user and point the connection at it.</remarks>
    private static async Task<Guid> NewConnectionAsync(Guid tenantId, string engine, string provider, bool activate = true, (string Target, string Scope)? pair = null)
    {
        var maker = UserFor(tenantId, 0);
        var checker = UserFor(tenantId, 1);
        var definition = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, @P, N'Capability test definition', N'globe', @U);",
            ("@D", definition), ("@T", tenantId), ("@K", FixedTestData.UniqueName("capdef")), ("@E", engine), ("@P", provider), ("@U", maker));
        var connection = await ConnectorFrameworkSupport.NewConnectionAsync(tenantId, definition, maker);
        if (activate)
        {
            var revision = Guid.NewGuid();
            await ExecAsync(
                "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @CT, @CS, @A);",
                ("@R", revision), ("@C", connection), ("@T", tenantId), ("@CT", pair?.Target), ("@CS", pair?.Scope), ("@A", maker));
            await ConnectorFrameworkSupport.ActivateRevisionAsync(revision, checker);
            await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revision), ("@C", connection));
        }

        return connection;
    }

    /// <summary>Creates an agent through the writer.</summary>
    /// <param name="actor">The creator.</param>
    /// <returns>The agent id.</returns>
    private static Task<Guid> NewAgentAsync(Actor actor) =>
        actor.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("cap-agent"), null), default);

    /// <summary>A draft with the given declarations.</summary>
    /// <param name="declarations">The declarations.</param>
    /// <returns>The draft.</returns>
    private static AgentDraft Draft(params CapabilityDeclaration[] declarations) => CatalogTestSupport.AgentDraft() with { Capabilities = declarations };

    /// <summary>Saves a draft and expects the validation refusal code.</summary>
    /// <param name="actor">The author.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="draft">The draft.</param>
    /// <returns>The refusal.</returns>
    private static async Task<AgentCatalogValidationException> RefusedAsync(Actor actor, Guid agentId, AgentDraft draft) =>
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => actor.Agents.SaveDraftVersionAsync(agentId, draft, default));

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Registry
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The real capability list, read from the tables through the real cached reader.</summary>
    /// <returns>The loaded list.</returns>
    private static Task<CapabilityCatalog> CatalogAsync() => RealCapabilityCatalog.GetAsync(default);

    /// <summary>Every operation the list names for a connector-backed capability exists in connectors.ConnectorOperations and is Available (and the availability reader agrees).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Load the list from the tables.
    /// 2. For each capability that has a connector type, look each operation up in connectors.ConnectorOperations and require Available.
    /// 3. calculate is connection-less and its engine (Expressions) has no connector rows: it is asserted to have no connector type and no catalog rows.
    /// </remarks>
    [Fact]
    public async Task Every_listed_operation_exists_and_is_Available()
    {
        await MainTenantAsync();
        var catalog = await CatalogAsync();
        var reader = new SqlConnectorAvailabilityReader(ConnectionString);
        foreach (var capability in catalog.Types.Where(c => c.ConnectorType is not null))
        {
            foreach (var operation in capability.Operations)
            {
                var status = await TextValueAsync(
                    "SELECT o.Status FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.OperationKey = @K;",
                    ("@C", capability.ConnectorType), ("@K", operation.Key));
                Assert.True(status == "Available", $"{capability.Key}/{operation.Key} must exist in connectors.ConnectorOperations and be Available (found '{status}').");
                Assert.Null((await reader.GetAsync(capability.ConnectorType!, operation.Key, default)).RefusalCode);
            }
        }

        var calculate = catalog.Find(CapabilityRegistry.Calculate)!;
        Assert.Null(calculate.ConnectorType);
        Assert.False(calculate.RequiresConnection);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorOperations WHERE OperationKey = N'evaluate' AND ConnectorType IN (N'Expressions', N'Calculate');"));
    }

    /// <summary>The list the reader returns is exactly the rows of ref.CapabilityCodes and ref.CapabilityOperations (types, engines, connection need, secure text, class, enabled flag).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Load the list through the real reader.
    /// 2. Compare the type count and each type's row with a SELECT on ref.CapabilityCodes.
    /// 3. Compare the operation count and each operation's row (class, enabled) with a SELECT on ref.CapabilityOperations.
    /// 4. Every key the seed ships has an adapter in code, so none is flagged not available.
    /// </remarks>
    [Fact]
    public async Task The_list_comes_from_the_tables()
    {
        await MainTenantAsync();
        var catalog = await CatalogAsync();

        Assert.Equal(await ScalarAsync("SELECT COUNT(*) FROM ref.CapabilityCodes;"), catalog.Types.Count);
        Assert.Equal(await ScalarAsync("SELECT COUNT(*) FROM ref.CapabilityOperations;"), catalog.Types.Sum(t => t.Operations.Count));
        foreach (var capability in catalog.Types)
        {
            Assert.Equal(1, await ScalarAsync(
                "SELECT COUNT(*) FROM ref.CapabilityCodes WHERE CapabilityKey = @K AND RequiresConnection = @R AND ISNULL(EngineType, N'') = @E AND SupportsSecureText = @S AND DisplayName = @N;",
                ("@K", capability.Key), ("@R", capability.RequiresConnection), ("@E", capability.EngineType ?? string.Empty), ("@S", capability.SupportsSecureText), ("@N", capability.DisplayName)));
            foreach (var operation in capability.Operations)
            {
                Assert.Equal(1, await ScalarAsync(
                    "SELECT COUNT(*) FROM ref.CapabilityOperations WHERE CapabilityKey = @K AND OperationKey = @O AND IsWrite = @W AND IsEnabled = @E AND Description = @D;",
                    ("@K", capability.Key), ("@O", operation.Key), ("@W", operation.IsWrite), ("@E", operation.IsEnabled), ("@D", operation.Description)));
            }

            Assert.True(capability.IsAvailable, $"{capability.Key} is seeded and has an adapter in code.");
        }
    }

    /// <summary>The seeded data carries the agreed classes: click, type_into and the six browser write operations of 0084 (set_text, select_item, set_checked, send_hotkey, upload_file, handle_dialog) are Write, every other operation is Read, sql is read-only, only browser supports secure text; the listing carries the same.</summary>
    /// <remarks>Steps: 1. Load the list. 2. Check the seeded classes and order. 3. Map it through the listing reader and check the Read/Write text.</remarks>
    [Fact]
    public async Task Seeded_operation_classes_are_the_agreed_ones()
    {
        await MainTenantAsync();
        var catalog = await CatalogAsync();
        var browser = catalog.Find("browser")!;
        Assert.Equal(
            new[] { "click", "handle_dialog", "select_item", "send_hotkey", "set_checked", "set_text", "type_into", "upload_file" },
            browser.Operations.Where(o => o.IsWrite).Select(o => o.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.All(catalog.Find("sql")!.Operations, o => Assert.False(o.IsWrite));
        Assert.All(catalog.Find("calculate")!.Operations, o => Assert.False(o.IsWrite));
        Assert.Equal(new[] { "browser" }, catalog.Types.Where(t => t.SupportsSecureText).Select(t => t.Key).ToArray());

        var listed = await new CapabilityTypeReader(RealCapabilityCatalog).ListAsync(default);
        Assert.Equal(new[] { "browser", "sql", "calculate" }, listed.Select(t => t.Key).ToArray());
        Assert.Equal("Write", listed[0].Operations.Single(o => o.Key == "click").SideEffect);
        Assert.Equal("Read", listed[1].Operations.Single(o => o.Key == "query").SideEffect);
        Assert.False(listed[2].RequiresConnection);
        Assert.All(listed, t => Assert.True(t.IsAvailable));
    }

    /// <summary>A write operation or secure text needs a checker; read-only operations do not; an unknown capability or operation fails closed (decided from the loaded list).</summary>
    /// <param name="key">The capability key.</param>
    /// <param name="operations">The operation keys.</param>
    /// <param name="secureText">The secure-text asset name, or null.</param>
    /// <param name="expected">The expected decision.</param>
    /// <remarks>Steps: 1. Load the list. 2. Find the capability (null when unknown). 3. Ask the rule.</remarks>
    [Theory]
    [InlineData("browser", new[] { "open_browser", "get_text" }, null, false)]
    [InlineData("browser", new[] { "open_browser", "click" }, null, true)]
    [InlineData("browser", new[] { "type_into" }, null, true)]
    [InlineData("browser", new[] { "type_into", "get_text" }, "login-asset", true)]
    [InlineData("sql", new[] { "describe_schema", "read_table", "query" }, null, false)]
    [InlineData("calculate", new[] { "evaluate" }, null, false)]
    [InlineData("sql", new[] { "drop_table" }, null, true)]
    [InlineData("nope", new[] { "x" }, null, true)]
    public async Task The_rule_decides_from_the_list_whether_a_checker_is_needed(string key, string[] operations, string? secureText, bool expected)
    {
        await MainTenantAsync();
        var catalog = await CatalogAsync();
        Assert.Equal(expected, CapabilityRegistry.RequiresChecker(catalog.Find(key), operations, secureText));
    }

    /// <summary>The reader serves its cache inside the refresh interval and reloads after it (no per-request query).</summary>
    /// <remarks>Steps: 1. Read twice inside the interval and expect the same snapshot. 2. Advance a fake clock past the interval. 3. Expect a fresh snapshot with the same content.</remarks>
    [Fact]
    public async Task The_reader_caches_the_list_and_refreshes_after_the_interval()
    {
        await MainTenantAsync();
        var clock = new FakeClock();
        var reader = new SqlCapabilityCatalogReader(ConnectionString, TimeSpan.FromSeconds(30), clock);

        var first = await reader.GetAsync(default);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Same(first, await reader.GetAsync(default));

        clock.Advance(TimeSpan.FromSeconds(30));
        var reloaded = await reader.GetAsync(default);
        Assert.NotSame(first, reloaded);
        Assert.Equal(first.Types.Select(t => t.Key), reloaded.Types.Select(t => t.Key));
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Round trip
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The declarations saved on a draft come back from the reader exactly (browser, sql, calculate), a re-save replaces them, and a save with none clears them.</summary>
    [Fact]
    public async Task Declarations_round_trip_and_are_replaced_by_the_next_save()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var sql = await NewConnectionAsync(w.TenantId, "Relational", "SqlServer");
        var agentId = await NewAgentAsync(w.Author);

        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(
            new CapabilityDeclaration("browser", browser, BrowserRead),
            new CapabilityDeclaration("sql", sql, new[] { "describe_schema", "read_table", "query" }),
            new CapabilityDeclaration("calculate", null, new[] { "evaluate" })), default);

        var version = (await w.Author.AgentReader.GetVersionAsync(w.TenantId, versionId, default))!;
        Assert.Equal(3, version.Capabilities!.Count);
        var read = version.Capabilities.Single(c => c.CapabilityKey == "browser");
        Assert.Equal(browser, read.ConnectionId);
        Assert.Equal(BrowserRead.OrderBy(k => k), read.AllowedOperations.OrderBy(k => k));
        Assert.False(read.RequiresChecker);
        Assert.Null(version.Capabilities.Single(c => c.CapabilityKey == "calculate").ConnectionId);

        // The detail read carries them too, and a second save replaces rather than adds.
        await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("calculate", null, new[] { "evaluate" })), default);
        var detail = (await w.Author.AgentReader.GetAgentAsync(w.TenantId, agentId, default))!;
        Assert.Equal("calculate", Assert.Single(detail.Versions.Single().Capabilities!).CapabilityKey);

        await w.Author.Agents.SaveDraftVersionAsync(agentId, CatalogTestSupport.AgentDraft(), default);
        Assert.Empty((await w.Author.AgentReader.GetVersionAsync(w.TenantId, versionId, default))!.Capabilities!);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Validation
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A connection of another tenant is "not found", not "forbidden", and nothing is saved. The foreign connection lives in Test Main; the caller is in Acme Corp.</summary>
    [Fact]
    public async Task A_connection_of_another_tenant_is_refused_as_not_found()
    {
        var mainTenant = await MainTenantAsync();
        var foreignConnection = await NewConnectionAsync(mainTenant, "Browser", "playwright");
        var acme = await OtherTenantAsync();
        var actor = ActAs(acme, ForeignUser, AdminCodes);
        var agentId = await NewAgentAsync(actor);

        var refusal = await RefusedAsync(actor, agentId, Draft(new CapabilityDeclaration("browser", foreignConnection, BrowserRead)));

        Assert.Equal(CapabilityDeclarationService.ConnectionNotFoundCode, refusal.Code);
        Assert.Null((await actor.AgentReader.GetAgentAsync(acme, agentId, default))!.Agent.DraftVersionId);
    }

    /// <summary>A connection with no Active revision, and an archived one, are refused as inactive.</summary>
    [Fact]
    public async Task An_inactive_connection_is_refused()
    {
        var w = await NewWorldAsync();
        var noRevision = await NewConnectionAsync(w.TenantId, "Browser", "playwright", activate: false);
        var archived = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", FixedUser(0)), ("@C", archived));
        var agentId = await NewAgentAsync(w.Author);

        Assert.Equal(CapabilityDeclarationService.ConnectionInactiveCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", noRevision, BrowserRead)))).Code);
        Assert.Equal(CapabilityDeclarationService.ConnectionInactiveCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", archived, BrowserRead)))).Code);
    }

    /// <summary>A connection of the wrong engine is refused both ways (HTTP connection for browser, browser connection for sql).</summary>
    [Fact]
    public async Task A_connection_of_the_wrong_engine_is_refused()
    {
        var w = await NewWorldAsync();
        var http = await NewConnectionAsync(w.TenantId, "HttpApi", "generic");
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);

        Assert.Equal(CapabilityDeclarationService.EngineMismatchCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", http, BrowserRead)))).Code);
        Assert.Equal(CapabilityDeclarationService.EngineMismatchCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("sql", browser, new[] { "read_table" })))).Code);
    }

    /// <summary>Operations that are not the capability's (including another capability's, and a repeat) are refused; at least one operation is required.</summary>
    [Fact]
    public async Task Unknown_repeated_or_missing_operations_are_refused()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);

        Assert.Equal(CapabilityDeclarationService.OperationUnknownCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "read_table" })))).Code);
        Assert.Equal(CapabilityDeclarationService.OperationUnknownCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "inject_javascript" })))).Code);
        Assert.Equal(CapabilityDeclarationService.OperationDuplicateCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text", "get_text" })))).Code);
        Assert.Equal(CapabilityDeclarationService.OperationsRequiredCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", browser, Array.Empty<string>())))).Code);
    }

    /// <summary>An operation the catalog does not mark Available is refused with OPERATION_NOT_AVAILABLE (a stand-in availability reader marks click Planned; the real one is covered by the list test).</summary>
    /// <remarks>Steps: 1. Build a service with the stand-in availability reader. 2. Declare get_text and click. 3. Expect OPERATION_NOT_AVAILABLE.</remarks>
    [Fact]
    public async Task An_operation_that_is_not_Available_is_refused()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var service = new CapabilityDeclarationService(RealCapabilityCatalog, new SqlCapabilityConnectionReader(ConnectionString), new PlannedClick(), new SqlSecureTextAssetCheck(ConnectionString));

        var refusal = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            service.ValidateAsync(w.TenantId, null, new[] { new CapabilityDeclaration("browser", browser, new[] { "get_text", "click" }) }, default));

        Assert.Equal(ConnectorOperationRule.NotAvailableCode, refusal.Code);
    }

    /// <summary>One declaration per capability (so one connection per capability); a connection on calculate is refused; browser and sql need one; an unknown key is refused; calculate alone is accepted.</summary>
    [Fact]
    public async Task Shape_rules_one_connection_per_capability_and_calculate_has_none()
    {
        var w = await NewWorldAsync();
        var first = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var second = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);

        Assert.Equal(CapabilityDeclarationService.DuplicateCode, (await RefusedAsync(w.Author, agentId, Draft(
            new CapabilityDeclaration("browser", first, new[] { "get_text" }),
            new CapabilityDeclaration("browser", second, new[] { "extract_table" })))).Code);
        Assert.Equal(CapabilityDeclarationService.ConnectionNotAllowedCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("calculate", first, new[] { "evaluate" })))).Code);
        Assert.Equal(CapabilityDeclarationService.ConnectionRequiredCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", null, new[] { "get_text" })))).Code);
        Assert.Equal(CapabilityDeclarationService.UnknownCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("teleport", null, new[] { "go" })))).Code);

        var saved = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("calculate", null, new[] { "evaluate" })), default);
        Assert.NotEqual(Guid.Empty, saved);
    }

    /// <summary>Secure text: not on sql, needs type_into, must be a usable Credential asset of the connection's login; a matching asset is accepted and marks the declaration as needing a checker.</summary>
    [Fact]
    public async Task Secure_text_rules()
    {
        var w = await NewWorldAsync();
        var scope = FixedTestData.UniqueName("scope");
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright", pair: ("Browser", scope));
        var sql = await NewConnectionAsync(w.TenantId, "Relational", "SqlServer");
        var assetName = FixedTestData.UniqueName("login");
        var assetId = await ProjectLinkTestSupport.NewCredentialAssetAsync(w.TenantId, null, "Browser", scope, name: assetName);
        TrackRow("assets.Assets", "AssetId", assetId);
        var agentId = await NewAgentAsync(w.Author);

        Assert.Equal(CapabilityDeclarationService.SecureTextNotSupportedCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("sql", sql, new[] { "read_table" }, assetName)))).Code);
        Assert.Equal(CapabilityDeclarationService.SecureTextNeedsTypeCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text" }, assetName)))).Code);
        Assert.Equal("SECURE_TEXT_ASSET_NOT_FOUND",
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "type_into" }, FixedTestData.UniqueName("nope"))))).Code);

        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "type_into" }, assetName)), default);
        var stored = (await w.Author.AgentReader.GetVersionAsync(w.TenantId, versionId, default))!.Capabilities!.Single();
        Assert.Equal(assetName, stored.SecureTextAssetName);
        Assert.True(stored.RequiresChecker);
    }

    /// <summary>A writer built without the declaration service refuses any declaration instead of saving it unchecked (fail closed).</summary>
    [Fact]
    public async Task A_writer_without_the_declaration_service_refuses_declarations()
    {
        var tenant = await MainTenantAsync();
        var limits = new AgentCatalogLimits();
        var store = new SqlAgentCatalogStore(ConnectionString);
        var writer = new AgentCatalogWriter(
            store, new AllProjects(), GuardFor(tenant, FixedUser(6), AdminCodes), new CatalogValidation(limits), limits, SettingsService(limits),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentCatalogWriter>.Instance);
        var agentId = await NewAgentAsync(ActAs(tenant, FixedUser(6), AdminCodes));

        var refusal = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            writer.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("calculate", null, new[] { "evaluate" })), default));

        Assert.Equal("CAPABILITIES_UNAVAILABLE", refusal.Code);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // The list is data: disabled operations, rows with no adapter (test double at the reader seam only)
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>An operation switched off in the list cannot be newly declared; a published version that already holds it is unchanged.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Under the real list, save and publish (by a second person) a version that allows click.
    /// 2. Under a stand-in list where click is disabled, a new draft allowing click is refused with CAPABILITY_OPERATION_DISABLED; get_text alone is accepted.
    /// 3. The published version still reads back with click, and its frozen row is unchanged.
    /// </remarks>
    [Fact]
    public async Task A_disabled_operation_is_refused_for_new_drafts_but_published_versions_keep_it()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var publishedAgent = await NewAgentAsync(w.Author);
        var publishedVersion = await w.Author.Agents.SaveDraftVersionAsync(publishedAgent, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text", "click" })), default);
        await PublishAgentAsync(w.Checker, publishedVersion);

        var disabled = new StubCatalog(t => t with { Operations = t.Operations.Select(o => o.Key == "click" ? o with { IsEnabled = false } : o).ToArray() });
        var author = ActAs(w.TenantId, FixedUser(6), AdminCodes, capabilityCatalog: disabled);
        var newAgent = await NewAgentAsync(author);

        Assert.Equal(CapabilityDeclarationService.OperationDisabledCode,
            (await RefusedAsync(author, newAgent, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text", "click" })))).Code);
        Assert.NotEqual(Guid.Empty, await author.Agents.SaveDraftVersionAsync(newAgent, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text" })), default));

        var kept = (await author.AgentReader.GetVersionAsync(w.TenantId, publishedVersion, default))!.Capabilities!.Single();
        Assert.Contains("click", kept.AllowedOperations);
        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", publishedVersion)));
    }

    /// <summary>A row in the list with no run-time adapter is listed as not available and cannot be declared.</summary>
    /// <remarks>
    /// Steps:
    /// 1. A stand-in list adds a capability "teleport" (no adapter in code) with an operation "go".
    /// 2. The listing marks it not available and every seeded capability available.
    /// 3. Declaring it is refused with CAPABILITY_NOT_AVAILABLE; the real list refuses it as unknown.
    /// </remarks>
    [Fact]
    public async Task A_row_without_an_adapter_is_listed_not_available_and_cannot_be_declared()
    {
        var w = await NewWorldAsync();
        var noAdapter = new CapabilityType("teleport", "Teleport", "Not built yet.", false, null, null, false, CapabilityRegistry.HasAdapter("teleport"),
            new[] { new CapabilityOperation("go", "Go", "Go somewhere.", false) });
        var stub = new StubCatalog(addedType: noAdapter);
        var author = ActAs(w.TenantId, FixedUser(6), AdminCodes, capabilityCatalog: stub);
        var agentId = await NewAgentAsync(author);

        var listed = await new CapabilityTypeReader(stub).ListAsync(default);
        Assert.False(listed.Single(t => t.Key == "teleport").IsAvailable);
        Assert.All(listed.Where(t => t.Key != "teleport"), t => Assert.True(t.IsAvailable));
        Assert.Equal(CapabilityDeclarationService.NotAvailableCode,
            (await RefusedAsync(author, agentId, Draft(new CapabilityDeclaration("teleport", null, new[] { "go" })))).Code);
        Assert.Equal(CapabilityDeclarationService.UnknownCode,
            (await RefusedAsync(w.Author, agentId, Draft(new CapabilityDeclaration("teleport", null, new[] { "go" })))).Code);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Maker-checker
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A declared write operation needs a second person: the author is refused (nothing published), a different publisher succeeds.</summary>
    [Fact]
    public async Task A_declared_write_operation_needs_a_second_person_to_publish()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);
        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "open_browser", "click" })), default);
        Assert.True((await w.Author.AgentReader.GetVersionAsync(w.TenantId, versionId, default))!.Capabilities!.Single().RequiresChecker);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(w.Author, versionId));
        Assert.Equal("Draft", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));

        await PublishAgentAsync(w.Checker, versionId);
        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    /// <summary>IsWrite in the table drives second-person publish: when the list says get_text writes, its author cannot publish, and a different person can.</summary>
    /// <remarks>
    /// Steps:
    /// 1. A stand-in list marks get_text as a Write (the real list says Read).
    /// 2. Save a draft that allows only get_text through an author using the stand-in list.
    /// 3. The author is refused by maker-checker; nothing is published. A different person publishes it.
    /// </remarks>
    [Fact]
    public async Task IsWrite_in_the_list_drives_second_person_publish()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var writes = new StubCatalog(t => t with { Operations = t.Operations.Select(o => o.Key == "get_text" ? o with { IsWrite = true } : o).ToArray() });
        var author = ActAs(w.TenantId, FixedUser(6), AdminCodes, capabilityCatalog: writes);
        var checker = ActAs(w.TenantId, FixedUser(7), ApproverCodes, capabilityCatalog: writes);
        var agentId = await NewAgentAsync(author);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text" })), default);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(author, versionId));
        Assert.Equal("Draft", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));

        await PublishAgentAsync(checker, versionId);
        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    /// <summary>Secure text alone needs a second person: with no Write operation in the list, a declaration that sets secure text still cannot be published by its author (service level).</summary>
    /// <remarks>
    /// Steps:
    /// 1. A stand-in list marks type_into as a Read, so no operation of the declaration writes.
    /// 2. Create a Credential asset matching the connection's login and save a draft with type_into and that secure text.
    /// 3. The author is refused by maker-checker (secure text is the only reason); a different person publishes it.
    /// </remarks>
    [Fact]
    public async Task Secure_text_alone_needs_a_second_person_to_publish()
    {
        var w = await NewWorldAsync();
        var scope = FixedTestData.UniqueName("scope");
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright", pair: ("Browser", scope));
        var assetName = FixedTestData.UniqueName("login");
        var assetId = await ProjectLinkTestSupport.NewCredentialAssetAsync(w.TenantId, null, "Browser", scope, name: assetName);
        TrackRow("assets.Assets", "AssetId", assetId);
        var readOnly = new StubCatalog(t => t with { Operations = t.Operations.Select(o => o with { IsWrite = false }).ToArray() });
        var author = ActAs(w.TenantId, FixedUser(6), AdminCodes, capabilityCatalog: readOnly);
        var checker = ActAs(w.TenantId, FixedUser(7), ApproverCodes, capabilityCatalog: readOnly);
        var agentId = await NewAgentAsync(author);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "type_into" }, assetName)), default);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(author, versionId));
        Assert.Equal("Draft", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));

        await PublishAgentAsync(checker, versionId);
        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    /// <summary>A read-only declaration is unchanged by the new rule: the author may publish their own version.</summary>
    [Fact]
    public async Task A_read_only_declaration_may_be_published_by_its_author()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var sql = await NewConnectionAsync(w.TenantId, "Relational", "SqlServer");
        var agentId = await NewAgentAsync(w.Author);
        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(
            new CapabilityDeclaration("browser", browser, BrowserRead),
            new CapabilityDeclaration("sql", sql, new[] { "describe_schema", "read_table", "query" }),
            new CapabilityDeclaration("calculate", null, new[] { "evaluate" })), default);

        await PublishAgentAsync(w.Author, versionId);

        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    /// <summary>A connection archived after the draft was saved stops the publish (the declarations are judged again at publish), and nothing is published.</summary>
    [Fact]
    public async Task Publish_judges_the_declarations_again()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);
        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, BrowserRead)), default);
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", FixedUser(0)), ("@C", browser));

        var refusal = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishAgentAsync(w.Author, versionId));

        Assert.Equal(CapabilityDeclarationService.ConnectionInactiveCode, refusal.Code);
        Assert.Equal("Draft", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Triggers, by raw SQL
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A raw insert of one capability row (no secure text), used by the trigger tests that bypass the services.</summary>
    private const string InsertCapabilitySql =
        "INSERT INTO agents.AgentVersionCapabilities (AgentVersionId, CapabilityKey, TenantId, ConnectionId, AllowedOperations, RequiresChecker) VALUES (@V, @K, @T, @C, @O, @R);";

    /// <summary>Published rows cannot be changed, added to or deleted, in SQL itself (50344 for update and delete, 50345 for insert).</summary>
    [Fact]
    public async Task Capabilities_of_a_published_version_are_frozen_in_SQL()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);
        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text" })), default);
        await PublishAgentAsync(w.Author, versionId);

        Assert.Equal(50344, (await ConnectorFrameworkSupport.FailsAsync("UPDATE agents.AgentVersionCapabilities SET AllowedOperations = N'[\"click\"]', RequiresChecker = 1 WHERE AgentVersionId = @V;", ("@V", versionId))).Number);
        Assert.Equal(50344, (await ConnectorFrameworkSupport.FailsAsync("DELETE FROM agents.AgentVersionCapabilities WHERE AgentVersionId = @V;", ("@V", versionId))).Number);
        Assert.Equal(50345, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", versionId), ("@K", "calculate"), ("@T", w.TenantId), ("@C", null), ("@O", "[\"evaluate\"]"), ("@R", false))).Number);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersionCapabilities WHERE AgentVersionId = @V AND AllowedOperations = N'[\"get_text\"]';", ("@V", versionId)));
    }

    /// <summary>The tenant, connection-presence and engine rules hold in SQL, and one row per capability per version is a key.</summary>
    [Fact]
    public async Task Tenant_connection_engine_and_uniqueness_rules_hold_in_SQL()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var http = await NewConnectionAsync(w.TenantId, "HttpApi", "generic");
        var acme = await OtherTenantAsync();
        var acmeActor = ActAs(acme, ForeignUser, AdminCodes);
        var acmeAgent = await NewAgentAsync(acmeActor);
        var acmeDraft = await acmeActor.Agents.SaveDraftVersionAsync(acmeAgent, CatalogTestSupport.AgentDraft(), default);
        var agentId = await NewAgentAsync(w.Author);
        var draft = await w.Author.Agents.SaveDraftVersionAsync(agentId, CatalogTestSupport.AgentDraft(), default);

        // A row whose tenant is not the agent's tenant; a connection of another tenant.
        Assert.Equal(50346, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", acmeDraft), ("@K", "browser"), ("@T", w.TenantId), ("@C", browser), ("@O", "[\"get_text\"]"), ("@R", false))).Number);
        Assert.Equal(50346, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", acmeDraft), ("@K", "browser"), ("@T", acme), ("@C", browser), ("@O", "[\"get_text\"]"), ("@R", false))).Number);
        // A connection on calculate, and none on browser.
        Assert.Equal(50347, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", draft), ("@K", "calculate"), ("@T", w.TenantId), ("@C", browser), ("@O", "[\"evaluate\"]"), ("@R", false))).Number);
        Assert.Equal(50347, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", draft), ("@K", "browser"), ("@T", w.TenantId), ("@C", null), ("@O", "[\"get_text\"]"), ("@R", false))).Number);
        // The wrong engine.
        Assert.Equal(50349, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", draft), ("@K", "browser"), ("@T", w.TenantId), ("@C", http), ("@O", "[\"get_text\"]"), ("@R", false))).Number);
        // Operations must be a non-empty JSON array.
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(InsertCapabilitySql, ("@V", draft), ("@K", "browser"), ("@T", w.TenantId), ("@C", browser), ("@O", "[]"), ("@R", false)));
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(InsertCapabilitySql, ("@V", draft), ("@K", "browser"), ("@T", w.TenantId), ("@C", browser), ("@O", "not json"), ("@R", false)));

        // A good row, and the same capability twice.
        await ExecAsync(InsertCapabilitySql, ("@V", draft), ("@K", "browser"), ("@T", w.TenantId), ("@C", browser), ("@O", "[\"get_text\"]"), ("@R", false));
        var duplicate = await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", draft), ("@K", "browser"), ("@T", w.TenantId), ("@C", browser), ("@O", "[\"extract_table\"]"), ("@R", false));
        Assert.Equal(2627, duplicate.Number);
    }

    /// <summary>SQL refuses an author publishing a version that has a RequiresChecker row, even when the application is bypassed; a different publisher is accepted.</summary>
    [Fact]
    public async Task Maker_checker_is_repeated_in_SQL()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);
        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "click" })), default);
        const string publishSql = "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;";

        var refused = await ConnectorFrameworkSupport.FailsAsync(publishSql, ("@P", FixedUser(6)), ("@V", versionId));
        Assert.Equal(50348, refused.Number);

        await ExecAsync(publishSql, ("@P", FixedUser(7)), ("@V", versionId));
        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    /// <summary>The maker-checker trigger derives the decision from ref.CapabilityOperations, not from the stored flag: a row stored with RequiresChecker = 0 that allows click still stops its author.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Save a read-only draft through the writer, then replace its row by raw SQL with click and RequiresChecker = 0.
    /// 2. Publishing as the author is refused by the trigger (50348), though the flag says no checker.
    /// 3. A different publisher is accepted.
    /// </remarks>
    [Fact]
    public async Task The_maker_checker_trigger_does_not_trust_the_stored_flag()
    {
        var w = await NewWorldAsync();
        var browser = await NewConnectionAsync(w.TenantId, "Browser", "playwright");
        var agentId = await NewAgentAsync(w.Author);
        var versionId = await w.Author.Agents.SaveDraftVersionAsync(agentId, Draft(new CapabilityDeclaration("browser", browser, new[] { "get_text" })), default);
        await ExecAsync("UPDATE agents.AgentVersionCapabilities SET AllowedOperations = N'[\"click\"]', RequiresChecker = 0 WHERE AgentVersionId = @V;", ("@V", versionId));
        const string publishSql = "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;";

        Assert.Equal(50348, (await ConnectorFrameworkSupport.FailsAsync(publishSql, ("@P", FixedUser(6)), ("@V", versionId))).Number);

        await ExecAsync(publishSql, ("@P", FixedUser(7)), ("@V", versionId));
        Assert.Equal("Published", await TextValueAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }

    /// <summary>The guard trigger refuses, in SQL itself, an operation that is not in ref.CapabilityOperations and secure text on a capability that does not support it (50350).</summary>
    /// <remarks>Steps: 1. Save an empty draft and make a Relational connection. 2. Raw insert of an unlisted operation is refused. 3. Raw insert of secure text on sql is refused. 4. A listed read operation is accepted.</remarks>
    [Fact]
    public async Task The_guard_trigger_refuses_unlisted_operations_and_unsupported_secure_text()
    {
        var w = await NewWorldAsync();
        var sql = await NewConnectionAsync(w.TenantId, "Relational", "SqlServer");
        var agentId = await NewAgentAsync(w.Author);
        var draft = await w.Author.Agents.SaveDraftVersionAsync(agentId, CatalogTestSupport.AgentDraft(), default);
        const string secureSql = "INSERT INTO agents.AgentVersionCapabilities (AgentVersionId, CapabilityKey, TenantId, ConnectionId, AllowedOperations, SecureTextAssetName, RequiresChecker) VALUES (@V, @K, @T, @C, @O, @S, 1);";

        Assert.Equal(50350, (await ConnectorFrameworkSupport.FailsAsync(InsertCapabilitySql, ("@V", draft), ("@K", "sql"), ("@T", w.TenantId), ("@C", sql), ("@O", "[\"drop_table\"]"), ("@R", true))).Number);
        Assert.Equal(50350, (await ConnectorFrameworkSupport.FailsAsync(secureSql, ("@V", draft), ("@K", "sql"), ("@T", w.TenantId), ("@C", sql), ("@O", "[\"read_table\"]"), ("@S", "a-login"))).Number);

        await ExecAsync(InsertCapabilitySql, ("@V", draft), ("@K", "sql"), ("@T", w.TenantId), ("@C", sql), ("@O", "[\"read_table\"]"), ("@R", false));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersionCapabilities WHERE AgentVersionId = @V;", ("@V", draft)));
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
    // Stand-ins
    // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>An availability reader that reports every browser operation Available except click, which is Planned.</summary>
    private sealed class PlannedClick : IConnectorAvailabilityReader
    {
        /// <summary>Reports click Planned and everything else Available.</summary>
        /// <param name="connectorType">The connector type.</param>
        /// <param name="operationKey">The operation key.</param>
        /// <param name="cancellationToken">Ignored.</param>
        /// <returns>The facts.</returns>
        public Task<ConnectorAvailability> GetAsync(string connectorType, string? operationKey, CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectorAvailability(connectorType, operationKey, operationKey == "click" ? "Planned" : "Available", true));
    }

    /// <summary>A test double at the capability-list reader seam: the real list from the tables, changed in memory (a disabled operation, a different class, an added row with no adapter). It never writes a ref row.</summary>
    private sealed class StubCatalog : ICapabilityCatalogReader
    {
        private readonly Func<CapabilityType, CapabilityType>? _change;
        private readonly CapabilityType? _added;

        /// <summary>Creates the stand-in.</summary>
        /// <param name="change">Applied to every real capability type, or null to leave them as read.</param>
        /// <param name="addedType">A type appended to the list, or null.</param>
        public StubCatalog(Func<CapabilityType, CapabilityType>? change = null, CapabilityType? addedType = null)
        {
            _change = change;
            _added = addedType;
        }

        /// <summary>Reads the real list and applies the change.</summary>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <returns>The changed list.</returns>
        public async Task<CapabilityCatalog> GetAsync(CancellationToken cancellationToken)
        {
            var real = await RealCapabilityCatalog.GetAsync(cancellationToken);
            var types = real.Types.Select(t => _change is null ? t : _change(t)).ToList();
            if (_added is not null)
            {
                types.Add(_added);
            }

            return new CapabilityCatalog(types);
        }
    }

    /// <summary>A clock a test moves by hand.</summary>
    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

        /// <summary>Moves the clock forward.</summary>
        /// <param name="by">How far.</param>
        public void Advance(TimeSpan by) => _now += by;

        /// <summary>Gets the fake time.</summary>
        /// <returns>The current fake time.</returns>
        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>A project validator that accepts every project (these tests use tenant-wide agents).</summary>
    private sealed class AllProjects : IProjectValidator
    {
        /// <summary>Always true.</summary>
        /// <param name="projectId">Ignored.</param>
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(true);
    }
}
