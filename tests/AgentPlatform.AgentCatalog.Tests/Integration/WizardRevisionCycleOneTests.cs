// File: WizardRevisionCycleOneTests.cs
// Tests of revision cycle 1 of the connection wizard's server side (Security review findings WA-F01 to WA-F09, QA findings QA-A04 and QA-A05 for this project), over the REAL services
// and SQL stores:
//   * OwnedDefinitionLegacyRouteTests (WA-F01): a legacy draft save, file import (manifest, OpenAPI, Postman) and an import-by-URL accept into a definition the wizard OWNS are refused
//     with 409 USE_CONNECTION_WIZARD and write nothing; an unowned definition keeps its routes;
//   * ConnectionContractTests: the list carries typeKey, target (host only, no secret) and toolCount; the submission view carries display names beside the ids;
//   * ConnectionTestRequestHardeningTests (WA-F05, WA-F06, WA-F09): an unreadable definition refuses a test path; a refused sample request also writes a Denied discovery record (host
//     only); the REQUIRED audit record is written BEFORE the test row or import row exists;
//   * FileImportPreviewTests (WA-F08): the preview-only import parses and validates with the same importer and limits and stores NOTHING, audited as a discovery request;
//   * RateLimitBoundaryTests (QA-A05): a limit minus one is accepted; a row just outside the window is not counted; the limit itself is refused.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>WA-F01: legacy routes refuse a definition the wizard owns.</summary>
public sealed partial class OwnedDefinitionLegacyRouteTests
{
    /// <summary>A tenant, a wizard-saved connection (so its definition is owned) and the manifest of its Draft version.</summary>
    private static async Task<(WizardActor Maker, WizardSaveResult Saved, string Manifest)> OwnedAsync()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var manifest = (await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson;
        return (maker, saved, manifest);
    }

    /// <summary>The number of versions a definition has.</summary>
    private static Task<long> VersionsAsync(Guid definitionId) =>
        ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;", ("@D", definitionId));

    /// <summary>The legacy draft save into an owned definition is 409 USE_CONNECTION_WIZARD and the Draft is untouched.</summary>
    [Fact]
    public async Task LegacyDraftSave_Refused()
    {
        var (maker, saved, manifest) = await OwnedAsync();

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Definitions.SaveDraftAsync(saved.DefinitionId, manifest.Replace("/vendors", "/other", StringComparison.Ordinal), default));

        Assert.Equal("USE_CONNECTION_WIZARD", refused.Code);
        Assert.Equal(manifest, (await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson);
        Assert.Equal(1, await VersionsAsync(saved.DefinitionId));
    }

    /// <summary>A file import (manifest, OpenAPI, Postman) with a DefinitionId of an owned definition is 409 USE_CONNECTION_WIZARD before anything is parsed, and writes nothing.</summary>
    [Theory]
    [InlineData("manifest")]
    [InlineData("openapi")]
    [InlineData("postman")]
    public async Task FileImport_IntoOwnedDefinition_Refused(string format)
    {
        var (maker, saved, manifest) = await OwnedAsync();
        var target = new ImportTarget(saved.DefinitionId, null, null, null, null);

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => format switch
        {
            "manifest" => maker.Definitions.ImportManifestAsync(manifest, target, default),
            "openapi" => maker.Definitions.ImportOpenApiAsync("{}", target, default),
            _ => maker.Definitions.ImportPostmanAsync("{}", target, default),
        });

        Assert.Equal("USE_CONNECTION_WIZARD", refused.Code);
        Assert.Equal(1, await VersionsAsync(saved.DefinitionId));
        Assert.Equal(manifest, (await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson);
    }

    /// <summary>Accepting an import-by-URL job into an owned definition is 409 USE_CONNECTION_WIZARD; the Draft is untouched.</summary>
    [Fact]
    public async Task ImportByUrlAccept_IntoOwnedDefinition_Refused()
    {
        var (maker, saved, manifest) = await OwnedAsync();
        var jobId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.SpecImportJobs (JobId, TenantId, RequestedBy, Format, Status, CompletedAt, OutcomeCode, ProposalJson) VALUES (@J, @T, @U, N'openapi', N'Completed', SYSUTCDATETIME(), N'OK', @P);",
            ("@J", jobId), ("@T", maker.TenantId), ("@U", maker.UserId), ("@P", "{\"manifest\":" + manifest + "}"));

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Imports.AcceptAsync(jobId, new ImportTarget(saved.DefinitionId, null, null, null, null), default));

        Assert.Equal("USE_CONNECTION_WIZARD", refused.Code);
        Assert.Equal(1, await VersionsAsync(saved.DefinitionId));
    }

    /// <summary>A definition the wizard does not own keeps its legacy routes (no regression for W20).</summary>
    [Fact]
    public async Task UnownedDefinition_KeepsItsLegacyRoutes()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);
        var created = await maker.Definitions.CreateAsync(new NewDefinition(FixedTestData.UniqueName("legacy"), "HttpApi", "generic", "Legacy", "d", "http"), null, default);
        var manifest = (await maker.Definitions.GetVersionAsync(created.DefinitionVersionId, default)).ManifestJson;

        var versionId = await maker.Definitions.SaveDraftAsync(created.DefinitionId, manifest, default);
        var imported = await maker.Definitions.ImportManifestAsync(manifest, new ImportTarget(created.DefinitionId, null, null, null, null), default);

        Assert.Equal(created.DefinitionVersionId, versionId);
        Assert.Equal(versionId, imported.DefinitionVersionId);
    }
}

/// <summary>The list and submission view contracts the Console needs.</summary>
public sealed class ConnectionContractTests : SettingsTenantTests
{
    /// <summary>The list carries typeKey (rest-api), target (the base URL's host only: no path, no scheme, no credentials) and toolCount (tenant-wide tools pinned to the connection, archived ones excluded).</summary>
    [Fact]
    public async Task List_CarriesTypeTargetAndToolCount()
    {
        await ConnectorFrameworkSupport.EnsureDefinitionOperationAsync();
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(scope: "invoke", baseUrl: "https://api.example.test/v1/secret-looking-path", operations: new[] { Operation("list_vendors", "/vendors"), Operation("get_vendor", "/vendors/{id}") }), default);
        var before = (await maker.Connections.ListAsync(null, false, default)).Single(c => c.ConnectionId == saved.ConnectionId);
        Assert.Equal(("rest-api", "api.example.test", 0), (before.TypeKey, before.Target, before.ToolCount));

        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        var tools = await maker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, null), default);
        var after = (await maker.Connections.ListAsync(null, false, default)).Single(c => c.ConnectionId == saved.ConnectionId);
        var detail = (await maker.Connections.GetAsync(saved.ConnectionId, default)).Connection;

        Assert.Equal(2, tools.Count);
        Assert.Equal(("rest-api", "api.example.test", 2), (after.TypeKey, after.Target, after.ToolCount));
        Assert.Equal(2, detail.ToolCount);
        var json = JsonSerializer.Serialize(after, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"typeKey\":\"rest-api\"", json, StringComparison.Ordinal);
        Assert.Contains("\"target\":\"api.example.test\"", json, StringComparison.Ordinal);
        Assert.Contains("\"toolCount\":2", json, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-looking-path", json, StringComparison.Ordinal);

        // another tenant never sees this connection, so its tools never count
        var (_, other, _) = await NewTenantAsync(FixedTestData.AcmeCorp);
        Assert.DoesNotContain(await other.Connections.ListAsync(null, false, default), c => c.ConnectionId == saved.ConnectionId);
        Assert.Equal(tenant, maker.TenantId);
    }

    /// <summary>The type key and target helpers: non-default port shown, IPv6 bracketed, database target as server[:port]/database, garbage is null.</summary>
    [Theory]
    [InlineData("https://API.Example.test/v1", "api.example.test")]
    [InlineData("https://api.example.test:8443/v1?a=b", "api.example.test:8443")]
    [InlineData("https://[2001:db8::1]:8443/x", "[2001:db8::1]:8443")]
    [InlineData("not a url", null)]
    public void HostTarget_ShowsHostOnly(string url, string? expected) => Assert.Equal(expected, ConnectionTypeKeys.HostTarget(url));

    /// <summary>The type key follows the engine and provider; the database target omits the default port.</summary>
    [Fact]
    public void TypeKeys_AndDatabaseTarget()
    {
        Assert.Equal("rest-api", ConnectionTypeKeys.For("HttpApi", "generic"));
        Assert.Equal("sql-server", ConnectionTypeKeys.For("Relational", "SqlServer"));
        Assert.Equal("other", ConnectionTypeKeys.For("Other", "x"));
        Assert.Equal("db.example.test/erp", ConnectionTypeKeys.DatabaseTarget("db.example.test", 1433, "erp"));
        Assert.Equal("db.example.test:1444/erp", ConnectionTypeKeys.DatabaseTarget("db.example.test", 1444, "erp"));
    }

    /// <summary>The submission view carries the submitter's and every contributor's display name beside the ids (same order, never an e-mail address); a person outside the tenant is "Unknown user".
    /// The fixed Test Main users are members with their fixed display names (read from the database), and the fixed Outsider user belongs to no tenant.</summary>
    [Fact]
    public async Task SubmissionView_CarriesDisplayNames()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var editor = ActAsWizard(maker.TenantId, FixedTestData.Users.Outsider, CheckerCodes, maker.Audit);
        var makerName = await DisplayNameAsync(maker.UserId);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        await editor.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: (await maker.Connections.GetAsync(saved.ConnectionId, default)).Connection.Name), default); // editor is not a tenant member in the table
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);

        Assert.Equal(makerName, view.SubmitterName);
        Assert.Equal(view.Contributors, view.ContributorNames!.Select(p => p.UserId).ToList());
        Assert.Equal(makerName, view.ContributorNames!.Single(p => p.UserId == maker.UserId).DisplayName);
        Assert.Equal("Unknown user", view.ContributorNames!.Single(p => p.UserId == editor.UserId).DisplayName);
        Assert.DoesNotContain(view.ContributorNames!, p => p.DisplayName.Contains('@', StringComparison.Ordinal));
        Assert.Contains(maker.UserId, view.Contributors);
        Assert.Equal(submission.SubmittedBy, maker.UserId);
    }
}

/// <summary>An audit stand-in that looks in the database at the moment a Granted test record is written.</summary>
internal sealed class RowCheckingTestAudit : IConnectorTestAudit
{
    /// <summary>Per Granted record: whether the test row already existed when the record was written.</summary>
    public List<bool> RowExisted { get; } = new();

    /// <summary>True makes the REQUIRED write throw.</summary>
    public bool Fail { get; set; }

    /// <inheritdoc/>
    public async Task RecordAsync(ConnectorTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        if (auditEvent.Granted && auditEvent.TestId is { } id)
        {
            RowExisted.Add(await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", id)) > 0);
        }

        if (required && Fail)
        {
            throw new InvalidOperationException("audit down");
        }
    }
}

/// <summary>An audit stand-in that looks for the import job row at the moment a Granted record is written.</summary>
internal sealed class JobCheckingWizardAudit : IConnectionWizardAudit
{
    /// <summary>Per Granted import record: whether the job row already existed.</summary>
    public List<bool> RowExisted { get; } = new();

    /// <summary>Every event.</summary>
    public List<WizardAuditEvent> Events { get; } = new();

    /// <inheritdoc/>
    public async Task RecordAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        Events.Add(auditEvent);
        if (auditEvent.Outcome == WizardAuditOutcome.Granted && auditEvent.Kind == "ImportByUrl" && auditEvent.JobId is { } id)
        {
            RowExisted.Add(await ScalarAsync("SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE JobId = @I;", ("@I", id)) > 0);
        }
    }
}

/// <summary>A store whose definition versions cannot be read.</summary>
public class NoSchemaStoreProxy : System.Reflection.DispatchProxy
{
    /// <summary>The real store.</summary>
    public IConnectionStore Inner { get; set; } = null!;

    /// <inheritdoc/>
    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == "FindSchemaVersionAsync")
        {
            return Task.FromResult<DefinitionVersionRecord?>(null);
        }

        try
        {
            return targetMethod.Invoke(Inner, args);
        }
        catch (System.Reflection.TargetInvocationException ex)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
            throw;
        }
    }
}

/// <summary>WA-F05, WA-F06, WA-F09 on the request side.</summary>
public sealed class ConnectionTestRequestHardeningTests : SettingsTenantTests
{
    /// <summary>Builds a connection service over the given store and audit stand-ins for a maker.</summary>
    private static ConnectionService ServiceWith(WizardActor actor, IConnectionStore store, IConnectorTestAudit? testAudit, IConnectionWizardAudit? discovery) =>
        new(store, ConnectorServiceSupport.Policy, GuardFor(actor.TenantId, actor.UserId, MakerCodes), NullLogger<ConnectionService>.Instance, testAudit, null, discovery);

    /// <summary>WA-F05: when the definition's version cannot be read the credentialed test path is refused TEST_PATH_INVALID (fail closed), nothing is inserted, and a missing connection is the same not-found.</summary>
    [Fact]
    public async Task TestRequest_WithUnreadableDefinition_IsRefused()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var proxy = System.Reflection.DispatchProxy.Create<IConnectionStore, NoSchemaStoreProxy>();
        ((NoSchemaStoreProxy)(object)proxy).Inner = new SqlConnectionStore(ConnectionString);
        var service = ServiceWith(maker, proxy, maker.TestAudit, maker.Audit);

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => service.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "testRequest", "GET", "/vendors"), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Connections.RequestConnectionTestAsync(Guid.NewGuid(), new ConnectionTestRequest(null, "testRequest", "GET", "/vendors"), default));

        Assert.Equal("TEST_PATH_INVALID", refused.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TenantId = @T;", ("@T", tenant)));
        Assert.Contains(maker.TestAudit.Events, e => !e.Granted && e.ReasonCode == "TEST_PATH_INVALID");
    }

    /// <summary>WA-F06: every refusal of a SAMPLE request also writes connectors.discovery.requested Denied with kind SampleRequest, the code and the host only (never the URL, path or query).</summary>
    [Theory]
    [InlineData("https://other.example.test/v1/vendors", "SAMPLE_URL_NOT_UNDER_BASE_URL")]
    [InlineData("https://api.example.test/v1/vendors?api_key=abc123", "TEST_PATH_INVALID")]
    public async Task RefusedSampleRequest_WritesADeniedDiscoveryRecord(string url, string code)
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "sampleRequest", null, null, url), default));

        var denied = Assert.Single(maker.Audit.Events, e => e.TenantId == tenant && e.Action == WizardAuditAction.DiscoveryRequested && e.Outcome == WizardAuditOutcome.Denied);
        Assert.Equal(("SampleRequest", code, "api.example.test:443", saved.ConnectionId), (denied.Kind, denied.ReasonCode, denied.Host, denied.ConnectionId));
        Assert.DoesNotContain("api_key", System.Text.Json.JsonSerializer.Serialize(denied), StringComparison.Ordinal);
        Assert.DoesNotContain("/vendors", System.Text.Json.JsonSerializer.Serialize(denied), StringComparison.Ordinal);
    }

    /// <summary>WA-F06: a REACHABILITY or TEST request refusal writes no discovery record (only a sample request is a discovery).</summary>
    [Fact]
    public async Task RefusedTestRequest_WritesNoDiscoveryRecord()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "testRequest", "GET", "/vendors?api_key=abc"), default));

        Assert.DoesNotContain(maker.Audit.Events, e => e.Action == WizardAuditAction.DiscoveryRequested);
    }

    /// <summary>WA-F09: the REQUIRED test audit record is written BEFORE the test row exists; with the audit down nothing is inserted.</summary>
    [Fact]
    public async Task TestAudit_IsWrittenBeforeTheRow()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var audit = new RowCheckingTestAudit();
        var service = ServiceWith(maker, new SqlConnectionStore(ConnectionString), audit, maker.Audit);

        var test = await service.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "testRequest", "GET", "/vendors"), default);

        Assert.Equal(new[] { false }, audit.RowExisted);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", test.TestId)));
        audit.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "reachability"), default));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TenantId = @T;", ("@T", tenant)));
    }

    /// <summary>WA-F09: the REQUIRED import audit record is written BEFORE the job row exists.</summary>
    [Fact]
    public async Task ImportAudit_IsWrittenBeforeTheRow()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var audit = new JobCheckingWizardAudit();
        var guard = GuardFor(tenant, maker.UserId, MakerCodes);
        var service = new SpecImportService(new SqlSpecImportStore(ConnectionString), new SqlConnectionStore(ConnectionString), maker.Definitions, ConnectorServiceSupport.Policy, guard, NullLogger<SpecImportService>.Instance, audit);

        var job = await service.RequestAsync(new SpecImportRequest("openapi", "https://api.example.test/o.json?version=2", null), default);

        Assert.Equal(new[] { false }, audit.RowExisted);
        Assert.Equal(job.JobId, Assert.Single(audit.Events, e => e.Outcome == WizardAuditOutcome.Granted).JobId);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE JobId = @J;", ("@J", job.JobId)));
    }
}

/// <summary>WA-F08: the preview-only file import stores nothing.</summary>
public sealed class FileImportPreviewTests : SettingsTenantTests
{
    /// <summary>The petstore OpenAPI fixture text.</summary>
    private static string Petstore() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "petstore.openapi.json"));

    /// <summary>The number of definitions, versions and import jobs a tenant holds (what a preview must leave unchanged).</summary>
    private static Task<long> StoredAsync(Guid tenant) =>
        ScalarAsync("SELECT (SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T) + (SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE TenantId = @T) + (SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T);", ("@T", tenant));

    /// <summary>An OpenAPI file previews into a validated manifest with the importer's hint and skipped list, and nothing is stored (no definition, no version, no job); the preview is audited as a Granted discovery request of kind ImportFile.</summary>
    [Fact]
    public async Task OpenApiPreview_StoresNothing_AndIsAudited()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var before = await StoredAsync(tenant);

        var preview = await maker.Imports.PreviewFileAsync("openapi", Petstore(), default);

        Assert.Equal("https://petstore.example.test/v1", preview.Hint.BaseUrl);
        Assert.Equal("apiKey", preview.Hint.AuthType);
        Assert.Equal(2, preview.Skipped.Count);
        using (var manifest = JsonDocument.Parse(preview.ManifestJson))
        {
            Assert.Equal("HttpApi", manifest.RootElement.GetProperty("engine").GetString());
        }

        Assert.Equal(before, await StoredAsync(tenant)); // the held tenant keeps the durable rows of earlier tests, so "nothing stored" is "unchanged"
        var audit = Assert.Single(maker.Audit.Events, e => e.Action == WizardAuditAction.DiscoveryRequested && e.Outcome == WizardAuditOutcome.Granted);
        Assert.Equal(("ImportFile", null), (audit.Kind, audit.Host));
    }

    /// <summary>A manifest file previews too (identity properties dropped); the manifest format accepts what an import accepts.</summary>
    [Fact]
    public async Task ManifestPreview_StoresNothing()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var manifest = (await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson;
        var before = await StoredAsync(tenant);

        var preview = await maker.Imports.PreviewFileAsync("manifest", manifest, default);

        Assert.Contains("list_vendors", preview.ManifestJson, StringComparison.Ordinal);
        Assert.Equal(before, await StoredAsync(tenant));
    }

    /// <summary>Refusals keep the importer's codes and are audited Denied: a bad format, content over 2 MiB, an external reference, a draft that does not validate. Nothing is stored.</summary>
    [Theory]
    [InlineData("soap", "{}", "IMPORT_FORMAT_INVALID")]
    [InlineData("openapi", "TOO_LARGE", "IMPORT_TOO_LARGE")]
    [InlineData("openapi", "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"x\"},\"paths\":{\"/a\":{\"get\":{\"parameters\":[{\"$ref\":\"https://evil.example/p\"}],\"responses\":{}}}}}", "IMPORT_EXTERNAL_REF")]
    [InlineData("openapi", "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"w\"},\"paths\":{\"/a\":{\"post\":{\"responses\":{}}}}}", "MANIFEST_INVALID")]
    public async Task Refusals_AreCodedAndAudited(string format, string content, string code)
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var before = await StoredAsync(tenant);

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(
            () => maker.Imports.PreviewFileAsync(format, content == "TOO_LARGE" ? new string('x', 2 * 1024 * 1024 + 1) : content, default));

        Assert.Equal(code, refused.Code);
        Assert.Equal(before, await StoredAsync(tenant));
        Assert.Contains(maker.Audit.Events, e => e.Action == WizardAuditAction.DiscoveryRequested && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == code && e.Kind == "ImportFile");
    }

    /// <summary>The preview needs connectors.manage, and with the required audit record unwritable nothing is parsed.</summary>
    [Fact]
    public async Task Preview_NeedsManage_AndAudit()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);
        var viewer = ActAsWizard(maker.TenantId, UserFor(maker.TenantId, 6), new[] { "agents.view" });

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Imports.PreviewFileAsync("openapi", Petstore(), default));
        maker.Audit.FailRequired = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => maker.Imports.PreviewFileAsync("openapi", Petstore(), default));
    }
}

/// <summary>QA-A05: the boundaries of every rate limit.</summary>
public sealed class RateLimitBoundaryTests : SettingsTenantTests
{
    /// <summary>A tenant with two makers and one saved connection.</summary>
    private static async Task<(WizardActor Maker, WizardActor Other, WizardSaveResult Saved)> ConnectionAsync()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);
        var other = await AnotherAsync(maker, MakerCodes);
        return (maker, other, await maker.Wizard.SaveDraftAsync(Save(), default));
    }

    /// <summary>Inserts completed test rows requested by a user a number of seconds ago (to fill a rate-limit window).</summary>
    private static Task AddTestsAsync(WizardActor actor, WizardActor by, WizardSaveResult saved, int count, int secondsAgo) =>
        count == 0
            ? Task.CompletedTask
            : ExecAsync(
                @"INSERT INTO connectors.ConnectionTests (TenantId, ConnectionId, RevisionId, RequestedBy, RequestedAt, Status, ClaimedAt, CompletedAt, ResultCode)
                  SELECT TOP (@N) @T, @C, @R, @U, DATEADD(SECOND, -@S, SYSUTCDATETIME()), N'Completed', SYSUTCDATETIME(), SYSUTCDATETIME(), N'OK' FROM sys.all_objects;",
                ("@N", count), ("@T", actor.TenantId), ("@C", saved.ConnectionId), ("@R", saved.RevisionId), ("@U", by.UserId), ("@S", secondsAgo));

    /// <summary>Inserts completed import jobs requested by a user a number of seconds ago (to fill a rate-limit window).</summary>
    private static Task AddImportsAsync(WizardActor actor, WizardActor by, int count, int secondsAgo) =>
        count == 0
            ? Task.CompletedTask
            : ExecAsync(
                @"INSERT INTO connectors.SpecImportJobs (TenantId, RequestedBy, RequestedAt, Format, Status, CompletedAt, OutcomeCode)
                  SELECT TOP (@N) @T, @U, DATEADD(SECOND, -@S, SYSUTCDATETIME()), N'openapi', N'Completed', SYSUTCDATETIME(), N'OK' FROM sys.all_objects;",
                ("@N", count), ("@T", actor.TenantId), ("@U", by.UserId), ("@S", secondsAgo));

    /// <summary>Requests a reachability test of the saved connection.</summary>
    private static Task<ConnectionTestRecord> Request(WizardActor actor, WizardSaveResult saved) =>
        actor.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "reachability"), default);

    /// <summary>Runs the call and asserts that it is accepted, or refused as rate limited with the given code.</summary>
    private static async Task Expect(bool accepted, string? code, Func<Task> call)
    {
        if (accepted)
        {
            await call();
        }
        else
        {
            var ex = await Assert.ThrowsAsync<ConnectorRateLimitedException>(call);
            Assert.Equal(code, ex.Code);
        }
    }

    /// <summary>Per user: 10 tests per rolling 10 minutes. Nine inside the window are accepted; nine inside plus five just outside (10.5 minutes ago) are still accepted; ten inside are refused with TEST_RATE_LIMITED.</summary>
    [Theory]
    [InlineData(9, 0, true)]
    [InlineData(9, 5, true)]
    [InlineData(10, 0, false)]
    public async Task TestRequests_PerUserWindow(int inside, int outside, bool accepted)
    {
        var (maker, _, saved) = await ConnectionAsync();
        await AddTestsAsync(maker, maker, saved, inside, 570);
        await AddTestsAsync(maker, maker, saved, outside, 630);

        await Expect(accepted, "TEST_RATE_LIMITED", () => Request(maker, saved));
    }

    /// <summary>Per connection: 20 tests per rolling hour (rows by another user, so no other limit is touched). 19 inside are accepted; 19 inside plus five just outside are accepted; 20 inside are refused.</summary>
    [Theory]
    [InlineData(19, 0, true)]
    [InlineData(19, 5, true)]
    [InlineData(20, 0, false)]
    public async Task TestRequests_PerConnectionWindow(int inside, int outside, bool accepted)
    {
        var (maker, other, saved) = await ConnectionAsync();
        await AddTestsAsync(maker, other, saved, inside, 3500);
        await AddTestsAsync(maker, other, saved, outside, 3700);

        await Expect(accepted, "TEST_RATE_LIMITED", () => Request(maker, saved));
    }

    /// <summary>Per tenant: 10 tests per rolling minute (rows by another user). Nine inside are accepted; nine inside plus five just outside (70 seconds ago) are accepted; ten inside are refused.</summary>
    [Theory]
    [InlineData(9, 0, true)]
    [InlineData(9, 5, true)]
    [InlineData(10, 0, false)]
    public async Task TestRequests_PerTenantMinute(int inside, int outside, bool accepted)
    {
        var (maker, other, saved) = await ConnectionAsync();
        await AddTestsAsync(maker, other, saved, inside, 50);
        await AddTestsAsync(maker, other, saved, outside, 70);

        await Expect(accepted, null, () => Request(maker, saved));
    }

    /// <summary>Import per user: 10 per rolling 10 minutes. Nine inside accepted; nine inside plus five just outside accepted; ten inside refused with IMPORT_RATE_LIMITED.</summary>
    [Theory]
    [InlineData(9, 0, true)]
    [InlineData(9, 5, true)]
    [InlineData(10, 0, false)]
    public async Task Imports_PerUserWindow(int inside, int outside, bool accepted)
    {
        var (maker, _, _) = await ConnectionAsync();
        await AddImportsAsync(maker, maker, inside, 570);
        await AddImportsAsync(maker, maker, outside, 630);

        await Expect(accepted, "IMPORT_RATE_LIMITED", () => maker.Imports.RequestAsync(new SpecImportRequest("openapi", "https://api.example.test/o.json?version=2", null), default));
    }

    /// <summary>Import per tenant: 30 per rolling hour (rows by another user). 29 inside accepted; 29 inside plus five just outside accepted; 30 inside refused.</summary>
    [Theory]
    [InlineData(29, 0, true)]
    [InlineData(29, 5, true)]
    [InlineData(30, 0, false)]
    public async Task Imports_PerTenantHour(int inside, int outside, bool accepted)
    {
        var (maker, other, _) = await ConnectionAsync();
        await AddImportsAsync(maker, other, inside, 3500);
        await AddImportsAsync(maker, other, outside, 3700);

        await Expect(accepted, "IMPORT_RATE_LIMITED", () => maker.Imports.RequestAsync(new SpecImportRequest("openapi", "https://api.example.test/o.json?version=2", null), default));
    }
}
