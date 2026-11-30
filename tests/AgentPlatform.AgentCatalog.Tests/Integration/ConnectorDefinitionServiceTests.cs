// File: ConnectorDefinitionServiceTests.cs
// Real-database tests of the connector definition service (build-connector-framework part 1; controls C1 to C6, C7, C9, C14, C15, C17,
// C20). The real SQL stores and the real services run over the test database; the only seams are the caller accessors. Claims about data
// are asserted with plain SQL that bypasses the services (a test oracle), for example "no row is written" and "the stored text contains no
// secret". The SQL triggers have their own tests (ConnectorDefinitionSqlTests); these prove the SERVICE rules on top of them.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Definition service: identity, maker-checker, concurrency, refusals, import, kill switches, audit, isolation.</summary>
public sealed class ConnectorDefinitionServiceTests
{
    /// <summary>C1: a manifest file that carries another tenant, user, id and status is imported as a Draft in the caller's tenant by the caller; none of it is stored.</summary>
    [Fact]
    public async Task BodyAndManifestIdentityFieldsAreIgnored()
    {
        var (tenant, maker, _) = await NewTenantAsync();
        var foreignTenant = Guid.NewGuid();
        var foreignUser = Guid.NewGuid();
        var file = JsonNode.Parse(Manifest())!.AsObject();
        file["tenantId"] = foreignTenant.ToString();
        file["authoredBy"] = foreignUser.ToString();
        file["publishedBy"] = foreignUser.ToString();
        file["status"] = "Published";
        file["definitionId"] = Guid.NewGuid().ToString();
        file["id"] = Guid.NewGuid().ToString();

        var imported = await maker.Definitions.ImportManifestAsync(file.ToJsonString(), new ImportTarget(null, NewKey(), "Imported", null, null), default);

        Assert.Equal(tenant, await ScalarGuidAsync("SELECT TenantId FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", imported.DefinitionId));
        Assert.Equal(maker.UserId, await ScalarGuidAsync("SELECT AuthoredBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", imported.DefinitionVersionId));
        Assert.Equal(maker.UserId, await ScalarGuidAsync("SELECT CreatedBy FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", imported.DefinitionId));
        Assert.Equal("Draft", await StatusAsync(imported.DefinitionVersionId));
        var stored = await ScalarTextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", imported.DefinitionVersionId);
        Assert.DoesNotContain(foreignUser.ToString(), stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(foreignTenant.ToString(), stored, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>C4: the author is refused even holding connectors.publish; a second Admin publishes; a checker who edits then publishes is refused; an importer is the author and is refused; a caller without connectors.publish is refused.</summary>
    [Fact]
    public async Task MakerChecker()
    {
        var tenant = await MainTenantAsync();
        var author = ActAsConnector(tenant, UserFor(tenant, 6), ConnectorAdminCodes);
        var second = ActAsConnector(tenant, UserFor(tenant, 7), ConnectorAdminCodes);

        // (a) the author, holding connectors.publish, is refused with the maker-checker exception
        var created = await CreateDefinitionAsync(author);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(async () =>
            await author.Definitions.PublishAsync(created.DefinitionVersionId, await TokenAsync(author, created.DefinitionVersionId), default));
        Assert.Equal("Draft", await StatusAsync(created.DefinitionVersionId));

        // (b) a second Admin publishes it
        await second.Definitions.PublishAsync(created.DefinitionVersionId, await TokenAsync(second, created.DefinitionVersionId), default);
        Assert.Equal("Published", await StatusAsync(created.DefinitionVersionId));
        Assert.Equal(second.UserId, await ScalarGuidAsync("SELECT PublishedBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", created.DefinitionVersionId));

        // (c) the checker edits (becomes the author of the next draft) and then publishes it: refused
        var next = await second.Definitions.SaveDraftAsync(created.DefinitionId, Manifest(m => m["version"] = "1.1.0"), default);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(async () =>
            await second.Definitions.PublishAsync(next, await TokenAsync(second, next), default));

        // (d) an importer is the author and cannot publish what they imported
        var imported = await second.Definitions.ImportManifestAsync(Manifest(), new ImportTarget(null, NewKey(), "Imp", null, null), default);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(async () =>
            await second.Definitions.PublishAsync(imported.DefinitionVersionId, imported.RowVersion, default));

        // (f) a caller without connectors.publish is refused (403 at the route)
        var maker = ActAsConnector(tenant, UserFor(tenant, 8), MakerCodes);
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(async () =>
            await maker.Definitions.PublishAsync(next, await TokenAsync(maker, next), default));
    }

    /// <summary>C5: a stale token is a conflict and nothing changes; a missing token is 428; a malformed one is 400; two concurrent publishes with one token: exactly one wins.</summary>
    [Fact]
    public async Task PublishConcurrency()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var created = await CreateDefinitionAsync(maker);
        var stale = await TokenAsync(checker, created.DefinitionVersionId);

        // the author saves new content: the reviewer's token is now stale
        await maker.Definitions.SaveDraftAsync(created.DefinitionId, Manifest(m => m["version"] = "2.0.0"), default);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, stale, default));
        Assert.Equal("Draft", await StatusAsync(created.DefinitionVersionId));

        await Assert.ThrowsAsync<AgentCatalogPreconditionRequiredException>(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, null, default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, "not-a-token", default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, "*", default));

        var token = await TokenAsync(checker, created.DefinitionVersionId);
        var racers = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try
            {
                await checker.Definitions.PublishAsync(created.DefinitionVersionId, token, default);
                return true;
            }
            catch (AgentCatalogConflictException)
            {
                return false;
            }
        })).ToArray();
        var outcomes = await Task.WhenAll(racers);
        Assert.Equal(1, outcomes.Count(won => won));
        Assert.Equal("Published", await StatusAsync(created.DefinitionVersionId));
    }

    /// <summary>C7, C8, C9 through the real service: an unknown engine or provider, a write method and a literal secret are refused with 400-class exceptions and NO row is written; the errors carry masked paths, never the secret.</summary>
    [Theory]
    [InlineData("engine")]
    [InlineData("provider")]
    [InlineData("method")]
    [InlineData("secret")]
    public async Task RefusedManifest_WritesNoRow_AndNeverEchoesTheSecret(string kind)
    {
        // The "no row written" check counts the tenant's definitions before and after, so no other test may create one meanwhile: the test holds Test Settings.
        await using var held = await HoldSecondTenantAsync();
        var (tenant, maker, _) = await NewTenantAsync(FixedTestData.TestSettings);
        const string Secret = "Bearer sk-live-do-not-echo-0123456789";
        var manifest = Manifest(m =>
        {
            switch (kind)
            {
                case "engine": m["engine"] = "Mongo"; break;
                case "provider": m["provider"] = "snowflake"; break;
                case "method": m["operations"]![0]!["http"]!["method"] = "POST"; break;
                default: m["headers"] = new JsonObject { ["X-Custom"] = Secret }; break;
            }
        });
        var before = await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T;", ("@T", tenant));

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => CreateDefinitionAsync(maker, manifest));

        Assert.Equal("MANIFEST_INVALID", error.Code);
        Assert.NotNull(error.Details);
        Assert.NotEmpty(error.Details!);
        Assert.DoesNotContain(Secret, error.Message + string.Join(" ", error.Details.Select(d => d.Path + d.Message)), StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T;", ("@T", tenant)));

        // the same refusal on a draft save of an existing definition: still no new row, the draft is unchanged
        var good = await CreateDefinitionAsync(maker);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.SaveDraftAsync(good.DefinitionId, manifest, default));
        Assert.Equal(1, await VersionCountAsync(good.DefinitionId));
    }

    /// <summary>C9, C13 at publish: publish re-validates the locked content, so a draft that no longer validates (the registry lost the engine) cannot be published.</summary>
    [Fact]
    public async Task PublishRevalidatesTheLockedContent()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var created = await CreateDefinitionAsync(maker);
        var token = await TokenAsync(checker, created.DefinitionVersionId);
        // simulate content that bypassed save validation (a direct SQL edit of the draft changes the row version too, so re-read the token)
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = REPLACE(ManifestJson, N'\"GET\"', N'\"POST\"') WHERE DefinitionVersionId = @V;", ("@V", created.DefinitionVersionId));
        token = await TokenAsync(checker, created.DefinitionVersionId);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, token, default));
        Assert.Contains(error.Details!, d => d.Code == "METHOD_NOT_ALLOWED");
        Assert.Equal("Draft", await StatusAsync(created.DefinitionVersionId));
    }

    /// <summary>C3 through the service: after publish the content is frozen; saving again creates the next version as a Draft and the published row is untouched; one draft at a time.</summary>
    [Fact]
    public async Task SaveAfterPublish_CreatesTheNextDraft_AndLeavesThePublishedVersionUntouched()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var (definitionId, versionId) = await PublishedDefinitionAsync(maker, checker);
        var publishedText = await ScalarTextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId);

        var draft1 = await maker.Definitions.SaveDraftAsync(definitionId, Manifest(m => m["version"] = "1.1.0"), default);
        var draft1Again = await maker.Definitions.SaveDraftAsync(definitionId, Manifest(m => m["version"] = "1.2.0"), default);

        Assert.NotEqual(versionId, draft1);
        Assert.Equal(draft1, draft1Again);
        Assert.Equal(2, await VersionCountAsync(definitionId));
        Assert.Equal(2, await ScalarAsync("SELECT VersionNumber FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", ("@D", draft1)));
        Assert.Equal(publishedText, await ScalarTextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId));
        Assert.Equal("Published", await StatusAsync(versionId));
        var detail = await checker.Definitions.GetAsync(definitionId, default);
        Assert.Equal(new[] { 2, 1 }, detail.Versions.Select(v => v.VersionNumber).ToArray());
    }

    /// <summary>C17: publish, deprecate, archive version, archive definition each record the acting user and time; the log is not the only record.</summary>
    [Fact]
    public async Task AuditColumnsRecordTheActingUser()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var (definitionId, versionId) = await PublishedDefinitionAsync(maker, checker);
        Assert.Equal(checker.UserId, await ScalarGuidAsync("SELECT PublishedBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId));
        Assert.Equal(maker.UserId, await ScalarGuidAsync("SELECT AuthoredBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId));
        Assert.True(await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D AND PublishedAt IS NOT NULL AND StatusChangedAt IS NOT NULL;", ("@D", versionId)) == 1);

        await maker.Definitions.DeprecateAsync(versionId, default);
        Assert.Equal("Deprecated", await StatusAsync(versionId));
        Assert.Equal(maker.UserId, await ScalarGuidAsync("SELECT StatusChangedBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId));

        await checker.Definitions.ArchiveAsync(definitionId, default);
        Assert.Equal("Archived", await StatusAsync(versionId));
        Assert.Equal(checker.UserId, await ScalarGuidAsync("SELECT StatusChangedBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId));
        Assert.Equal(checker.UserId, await ScalarGuidAsync("SELECT ArchivedBy FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", definitionId));
        Assert.True(await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D AND ArchivedAt IS NOT NULL;", ("@D", definitionId)) == 1);
    }

    /// <summary>C20: archive is a single-person kill switch, idempotent; an archived definition accepts no draft, is hidden from the default list and its versions are Archived.</summary>
    [Fact]
    public async Task ArchiveIsAnIdempotentKillSwitch()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var (definitionId, versionId) = await PublishedDefinitionAsync(maker, checker);

        await maker.Definitions.ArchiveAsync(definitionId, default);
        await maker.Definitions.ArchiveAsync(definitionId, default);
        await maker.Definitions.ArchiveVersionAsync(versionId, default);

        Assert.Equal("Archived", await StatusAsync(versionId));
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Definitions.SaveDraftAsync(definitionId, Manifest(), default));
        Assert.DoesNotContain(await checker.Definitions.ListAsync(false, default), d => d.DefinitionId == definitionId);
        Assert.Contains(await checker.Definitions.ListAsync(true, default), d => d.DefinitionId == definitionId && d.IsArchived);
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => ActAsConnector(maker.TenantId, maker.UserId, ViewerCodes).Definitions.ListAsync(true, default));
    }

    /// <summary>Deprecate is allowed only for a Published version (idempotent for Deprecated); a Draft cannot be deprecated.</summary>
    [Fact]
    public async Task DeprecateOnlyAPublishedVersion()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var draft = await CreateDefinitionAsync(maker);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Definitions.DeprecateAsync(draft.DefinitionVersionId, default));
        var (_, versionId) = await PublishedDefinitionAsync(maker, checker);
        await maker.Definitions.DeprecateAsync(versionId, default);
        await maker.Definitions.DeprecateAsync(versionId, default);
        Assert.Equal("Deprecated", await StatusAsync(versionId));
    }

    /// <summary>C2: tenant B sees the SAME not-found as for a random id, on every definition operation, lists never mix tenants, and nothing of A changes.</summary>
    [Fact]
    public async Task TenantIsolation_SameNotFound()
    {
        var (_, makerA, checkerA) = await NewTenantAsync();
        var (_, makerB, checkerB) = await NewTenantAsync(FixedTestData.AcmeCorp);
        var (definitionA, versionA) = await PublishedDefinitionAsync(makerA, checkerA);
        var draftA = await CreateDefinitionAsync(makerA);
        var token = await TokenAsync(checkerA, draftA.DefinitionVersionId);

        async Task<string> Probe(Guid definitionId, Guid versionId, Guid draftVersionId)
        {
            var messages = new List<string>();
            async Task Record(Func<Task> call) => messages.Add((await Assert.ThrowsAsync<AgentCatalogNotFoundException>(call)).Message);
            await Record(() => checkerB.Definitions.GetAsync(definitionId, default));
            await Record(() => checkerB.Definitions.GetVersionAsync(versionId, default));
            await Record(() => checkerB.Definitions.ExportAsync(versionId, default));
            await Record(() => makerB.Definitions.SaveDraftAsync(definitionId, Manifest(), default));
            await Record(() => checkerB.Definitions.PublishAsync(draftVersionId, token, default));
            await Record(() => makerB.Definitions.DeprecateAsync(versionId, default));
            await Record(() => makerB.Definitions.ArchiveVersionAsync(versionId, default));
            await Record(() => makerB.Definitions.ArchiveAsync(definitionId, default));
            await Record(() => makerB.Definitions.ImportManifestAsync(Manifest(), new ImportTarget(definitionId, null, null, null, null), default));
            return string.Join("|", messages);
        }

        var foreign = await Probe(definitionA, versionA, draftA.DefinitionVersionId);
        var random = await Probe(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(random, foreign);
        Assert.DoesNotContain(await checkerB.Definitions.ListAsync(true, default), d => d.DefinitionId == definitionA);
        Assert.Equal("Published", await StatusAsync(versionA));
        Assert.Equal("Draft", await StatusAsync(draftA.DefinitionVersionId));
        Assert.True(await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D AND ArchivedAt IS NULL;", ("@D", definitionA)) == 1);
    }

    /// <summary>C6 at the service: each operation re-checks its permission; a reader can read only.</summary>
    [Fact]
    public async Task ServicesRecheckPermissions()
    {
        var (tenant, maker, checker) = await NewTenantAsync();
        var (definitionId, versionId) = await PublishedDefinitionAsync(maker, checker);
        var viewer = ActAsConnector(tenant, UserFor(tenant, 6), ViewerCodes);
        var nobody = ActAsConnector(tenant, UserFor(tenant, 7), Array.Empty<string>());

        Assert.NotNull(await viewer.Definitions.GetAsync(definitionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Definitions.SaveDraftAsync(definitionId, Manifest(), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Definitions.DeprecateAsync(versionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Definitions.ArchiveAsync(definitionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Definitions.ImportManifestAsync(Manifest(), new ImportTarget(null, NewKey(), "x", null, null), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => maker.Definitions.PublishAsync(versionId, "0000000000000000", default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => nobody.Definitions.GetAsync(definitionId, default));
    }

    /// <summary>C15: the Postman import through the real service stores a draft with no script, password, key or token text, the path /users/{id}, the POST listed as skipped, and the importer as author.</summary>
    [Fact]
    public async Task PostmanImport_StoresNoScriptOrSecret_AndTheImporterIsTheAuthor()
    {
        var (tenant, _, checker) = await NewTenantAsync();
        var maker = ActAsConnector(tenant, UserFor(tenant, 6), ConnectorAdminCodes); // holds connectors.publish, so only the maker-checker rule can refuse it
        var text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "collection.postman.json"));

        var result = await maker.Definitions.ImportPostmanAsync(text, new ImportTarget(null, NewKey(), null, null, null), default);

        var stored = await ScalarTextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", result.DefinitionVersionId);
        foreach (var marker in new[] { "PRESCRIPT_MARKER", "TEST_SCRIPT_MARKER", "hunter2", "APIKEY_VALUE_MARKER", "ABCDEF-header-token", "eyJ" })
        {
            Assert.DoesNotContain(marker, stored, StringComparison.Ordinal);
        }

        Assert.Contains("\"/users/{id}\"", stored, StringComparison.Ordinal);
        Assert.Contains(result.Skipped, s => s.Name.StartsWith("POST", StringComparison.Ordinal));
        Assert.Equal("https://users.example.test/api", result.Hint.BaseUrl);
        Assert.Equal(maker.UserId, await ScalarGuidAsync("SELECT AuthoredBy FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", result.DefinitionVersionId));
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => maker.Definitions.PublishAsync(result.DefinitionVersionId, result.RowVersion, default));
        Assert.Equal("Users API", await ScalarTextAsync("SELECT DisplayName FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", result.DefinitionId));
        Assert.Equal(tenant, await ScalarGuidAsync("SELECT TenantId FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", result.DefinitionId));
        await checker.Definitions.PublishAsync(result.DefinitionVersionId, result.RowVersion, default);
    }

    /// <summary>C14, C15: an OpenAPI import (JSON and YAML) creates a definition or adds a draft to an existing one; an invalid import is not saved and returns coded errors; unsafe files are refused with their code.</summary>
    [Fact]
    public async Task OpenApiImport_ThroughTheService()
    {
        // The "nothing created" check counts the tenant's definitions before and after, so no other test may create one meanwhile: the test holds Test Settings.
        await using var held = await HoldSecondTenantAsync();
        var (_, maker, _) = await NewTenantAsync(FixedTestData.TestSettings);
        var json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "petstore.openapi.json"));
        var yaml = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "petstore.openapi.yaml"));

        var first = await maker.Definitions.ImportOpenApiAsync(json, new ImportTarget(null, NewKey(), null, null, null), default);
        Assert.Equal("https://petstore.example.test/v1", first.Hint.BaseUrl);
        Assert.Equal("apiKey", first.Hint.AuthType);
        Assert.Equal(2, first.Skipped.Count);

        // YAML into the same definition: the draft is replaced (still one draft) and the importer stays the author
        var second = await maker.Definitions.ImportOpenApiAsync(yaml, new ImportTarget(first.DefinitionId, null, null, null, null), default);
        Assert.Equal(first.DefinitionVersionId, second.DefinitionVersionId);
        Assert.Equal(1, await VersionCountAsync(first.DefinitionId));

        // a new definition without a key is refused and nothing is created
        var before = await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T;", ("@T", maker.TenantId));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.ImportOpenApiAsync(json, new ImportTarget(null, null, null, null, null), default));
        Assert.Equal(before, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T;", ("@T", maker.TenantId)));

        // only write operations: the draft does not validate, so it is not saved
        var writes = """{"openapi":"3.0.0","info":{"title":"w"},"paths":{"/a":{"post":{"responses":{}}}}}""";
        var invalid = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.ImportOpenApiAsync(writes, new ImportTarget(null, NewKey(), null, null, null), default));
        Assert.Contains(invalid.Details!, d => d.Code == "OPERATIONS_REQUIRED");

        // unsafe files keep their own codes
        var external = """{"openapi":"3.0.0","info":{"title":"x"},"paths":{"/a":{"get":{"parameters":[{"$ref":"https://evil.example/p"}],"responses":{}}}}}""";
        Assert.Equal("IMPORT_EXTERNAL_REF", (await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.ImportOpenApiAsync(external, new ImportTarget(null, NewKey(), null, null, null), default))).Code);
        Assert.Equal("IMPORT_YAML_ALIASES_NOT_SUPPORTED", (await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.ImportOpenApiAsync("openapi: 3.0.0\na: &x [1]\nb: *x\n", new ImportTarget(null, NewKey(), null, null, null), default))).Code);
        Assert.Equal("IMPORT_TOO_LARGE", (await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Definitions.ImportOpenApiAsync(new string('x', 2 * 1024 * 1024 + 1), new ImportTarget(null, NewKey(), null, null, null), default))).Code);
    }

    /// <summary>Export returns exactly the stored manifest text of the version, and a manifest exported from one definition imports into another (round trip).</summary>
    [Fact]
    public async Task ExportThenImport_RoundTrips()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var (_, versionId) = await PublishedDefinitionAsync(maker, checker);

        var exported = await checker.Definitions.ExportAsync(versionId, default);
        var imported = await maker.Definitions.ImportManifestAsync(exported, new ImportTarget(null, NewKey(), "Copy", null, null), default);

        Assert.Equal(await ScalarTextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId), exported);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(exported), JsonNode.Parse(await ScalarTextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", imported.DefinitionVersionId))));
        Assert.DoesNotContain("tenant", exported, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A duplicate key in the tenant is a conflict (409), not a server error; the same key in another tenant is allowed.</summary>
    [Fact]
    public async Task DuplicateKey_IsAConflict_PerTenant()
    {
        var (_, makerA, _) = await NewTenantAsync();
        await using var secondTenant = await HoldSecondTenantAsync();
        var (_, makerB, _) = await NewTenantAsync(FixedTestData.TestSettings);
        var key = NewKey();
        await makerA.Definitions.CreateAsync(new NewDefinition(key, "HttpApi", "generic", "One", "", "http"), Manifest(), default);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => makerA.Definitions.CreateAsync(new NewDefinition(key, "HttpApi", "generic", "Two", "", "http"), Manifest(), default));
        await makerB.Definitions.CreateAsync(new NewDefinition(key, "HttpApi", "generic", "Three", "", "http"), Manifest(), default);
        var bad = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => makerA.Definitions.CreateAsync(new NewDefinition("Bad Key!", "HttpApi", "generic", "x", "", "http"), Manifest(), default));
        Assert.Contains(bad.Details!, d => d.Code == "KEY_INVALID");
    }

    /// <summary>Creating without a manifest produces a valid starter draft the author can edit.</summary>
    [Fact]
    public async Task CreateWithoutManifest_ProducesAValidStarterDraft()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var created = await maker.Definitions.CreateAsync(new NewDefinition(NewKey(), "HttpApi", "generic", "Starter", "d", "api"), null, default);
        var version = await maker.Definitions.GetVersionAsync(created.DefinitionVersionId, default);
        Assert.Equal("Draft", version.Status);
        Assert.Contains("get_items", version.ManifestJson, StringComparison.Ordinal);
        await checker.Definitions.PublishAsync(created.DefinitionVersionId, version.RowVersion, default);
    }

    private static async Task<string> StatusAsync(Guid versionId) =>
        await ScalarTextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @D;", versionId);

    private static async Task<Guid> ScalarGuidAsync(string sql, Guid id) =>
        Guid.Parse(await ScalarTextAsync(sql, id));

    private static async Task<string> ScalarTextAsync(string sql, Guid id)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@D", id);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture)!;
    }
}
