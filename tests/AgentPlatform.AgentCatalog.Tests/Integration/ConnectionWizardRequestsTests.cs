// File: ConnectionWizardRequestsTests.cs
// The REQUEST sides of the connection wizard's outbound features and its draft tool generation (build-connection-wizard part A2), over the REAL services and SQL stores:
//   * SampleRequestTests (W15, request side): a pasted URL must be UNDER the Draft revision's base URL (same origin, path below the base path), carry no userinfo, fragment or dot
//     segment, and no secret (a secret-like query name or value is refused with TEST_PATH_INVALID and the plain message); only the VALIDATED PATH (never the URL) is stored; the
//     request is audited as a test AND as a discovery request (host only).
//   * SpecImportRequestTests (W16, request side): the Platform API validates and queues a job and never fetches: bad format, bad or signed URL (IMPORT_URL_SIGNED), the limits (one
//     open job per user, 10 per user per 10 minutes), the audit with the HOST ONLY, a job readable only by its requester, accept refused before the Runner finished.
//   * ConnectionDraftToolTests: draft tool versions from the chosen operations through the Agent Catalog's own writer; before approval 409 CONNECTION_NOT_APPROVED; read-only pins to
//     the Published version; never published here; a foreign project is the same not-found.
//   * LegacyConnectionCompatibilityTests (W20): connections and tools made with the old definition routes keep working: a second person activates through the OLD route, a pinned
//     tool is saved and published, and the wizard's contributor and submission machinery does not get in the way.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Sample request: the request side.</summary>
public sealed class SampleRequestTests : SettingsTenantTests
{
    private const string Base = "https://api.example.test/v1";

    private static async Task<(WizardActor Maker, WizardSaveResult Saved)> DraftAsync()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);
        return (maker, await maker.Wizard.SaveDraftAsync(Save(), default));
    }

    private static ConnectionTestRequest Sample(string url, string? method = null) => new(null, "sampleRequest", method, null, url);

    /// <summary>W15: only the validated path below the base URL is stored (never the URL, the host or a fragment of it); kind SampleRequest, method GET; the Draft revision is the one tested; the row is Pending for the Runner.</summary>
    [Fact]
    public async Task StoresOnlyThePath_OnTheDraftRevision()
    {
        var (maker, saved) = await DraftAsync();

        var test = await maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(Base + "/vendors/12?page=2&q=abc"), default);

        Assert.Equal(("SampleRequest", "Pending", saved.RevisionId), (test.Kind, test.Status, test.RevisionId));
        Assert.Equal("/vendors/12?page=2&q=abc", await TextAsync("SELECT RequestPath FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", test.TestId)));
        Assert.Equal("GET", await TextAsync("SELECT RequestMethod FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", test.TestId)));
        var everything = await TextAsync("SELECT CONCAT(Kind, '|', RequestMethod, '|', RequestPath, '|', Status) FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", test.TestId));
        Assert.DoesNotContain("api.example.test", everything, StringComparison.Ordinal);
    }

    /// <summary>W15: a URL that is not under the base URL is refused with SAMPLE_URL_NOT_UNDER_BASE_URL and inserts nothing: another host or port, a sibling path, a dot segment, userinfo, a fragment, a downgrade to http.</summary>
    [Theory]
    [InlineData("https://other.example.test/v1/vendors")]
    [InlineData("https://api.example.test:8443/v1/vendors")]
    [InlineData("https://api.example.test/v2/vendors")]
    [InlineData("https://api.example.test/v1x/vendors")]
    [InlineData("https://api.example.test/v1/../admin")]
    [InlineData("https://user:pw@api.example.test/v1/vendors")]
    [InlineData("https://api.example.test/v1/vendors#fragment")]
    [InlineData("http://api.example.test/v1/vendors")]
    [InlineData("")]
    [InlineData("not a url")]
    public async Task UrlNotUnderBaseUrl_Refused(string url)
    {
        var (maker, saved) = await DraftAsync();

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(url), default));

        Assert.Equal("SAMPLE_URL_NOT_UNDER_BASE_URL", refused.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
        Assert.Contains(maker.TestAudit.Events, e => !e.Granted && e.ReasonCode == "SAMPLE_URL_NOT_UNDER_BASE_URL");
    }

    /// <summary>W15: a secret in the URL is refused with TEST_PATH_INVALID and the plain "remove credentials" message, the text never echoes the URL, and nothing is stored: secret-like names, secret-shaped values, the credential parameter, a method other than GET and HEAD.</summary>
    [Theory]
    [InlineData("?api_key=abc123")]
    [InlineData("?apikey=abc123")]
    [InlineData("?access_token=abc123")]
    [InlineData("?password=hunter2")]
    [InlineData("?x=AKIAIOSFODNN7EXAMPLE")]
    [InlineData("?sig=abcdef")]
    [InlineData("?q=eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abc")]
    public async Task SecretInUrl_Refused(string query)
    {
        var (maker, saved) = await DraftAsync();

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(Base + "/vendors" + query), default));

        Assert.Equal("TEST_PATH_INVALID", refused.Code);
        Assert.Contains("Remove credentials from the URL", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }

    /// <summary>W15: a write method is refused (TEST_METHOD_NOT_ALLOWED); HEAD is allowed.</summary>
    [Fact]
    public async Task Method_IsGetOrHead()
    {
        var (maker, saved) = await DraftAsync();

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(Base + "/vendors", "POST"), default));
        var head = await maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(Base + "/vendors", "HEAD"), default);

        Assert.Equal("TEST_METHOD_NOT_ALLOWED", refused.Code);
        Assert.Equal("HEAD", await TextAsync("SELECT RequestMethod FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", head.TestId)));
    }

    /// <summary>W15 / W16 audit: an accepted sample request is audited as a test request (Granted) AND as a discovery request (kind SampleRequest, host and port only, test id as job id).</summary>
    [Fact]
    public async Task AcceptedSample_IsAuditedAsDiscovery_HostOnly()
    {
        var (maker, saved) = await DraftAsync();

        var test = await maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(Base + "/vendors?page=2"), default);

        Assert.Contains(maker.TestAudit.Events, e => e.Granted && e.Kind == "SampleRequest" && e.TestId == test.TestId);
        var discovery = Assert.Single(maker.Audit.Events, e => e.Action == WizardAuditAction.DiscoveryRequested);
        Assert.Equal(("SampleRequest", "api.example.test:443", test.TestId, saved.ConnectionId), (discovery.Kind, discovery.Host, discovery.JobId, discovery.ConnectionId));
        Assert.DoesNotContain("vendors", discovery.Host, StringComparison.Ordinal);
    }

    /// <summary>The kind and path rules of an ordinary test request still hold: an unknown kind is TEST_KIND_INVALID, the sample route needs a Draft or Active revision of the caller's tenant.</summary>
    [Fact]
    public async Task OtherKinds_AndForeignConnections()
    {
        var (maker, saved) = await DraftAsync();
        var (_, other, _) = await NewTenantAsync(FixedTestData.AcmeCorp);

        var kind = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "whatever", null, null, Base), default));

        Assert.Equal("TEST_KIND_INVALID", kind.Code);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => other.Connections.RequestConnectionTestAsync(saved.ConnectionId, Sample(Base + "/vendors"), default));
    }
}

/// <summary>Import by URL: the request side (the Platform API never fetches).</summary>
public sealed class SpecImportRequestTests : SettingsTenantTests
{
    private const string Url = "https://api.example.test/openapi.json";

    private static SpecImportRequest Request(string url = Url, string format = "openapi", Guid? connectionId = null) => new(format, url, connectionId);

    /// <summary>W16: a valid request inserts a Pending job for the Runner (URL held until the Runner clears it), returns it Pending and audits it with the HOST only.</summary>
    [Fact]
    public async Task Request_QueuesAPendingJob_AndAuditsTheHostOnly()
    {
        var (_, maker, _) = await NewTenantAsync(HeldTenant);

        var job = await maker.Imports.RequestAsync(Request(Url + "?version=2"), default);

        Assert.Equal("Pending", job.Status);
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.SpecImportJobs WHERE JobId = @J;", ("@J", job.JobId)));
        var audit = Assert.Single(maker.Audit.Events, e => e.Action == WizardAuditAction.DiscoveryRequested && e.Outcome == WizardAuditOutcome.Granted);
        Assert.Equal(("ImportByUrl", "api.example.test", job.JobId), (audit.Kind, audit.Host, audit.JobId));
        Assert.DoesNotContain("openapi", audit.Host, StringComparison.Ordinal);
    }

    /// <summary>W16: a bad format, a bad URL and a SIGNED or credentialed link are refused with their codes before anything is queued, and each refusal is audited Denied (host only).</summary>
    [Theory]
    [InlineData("openapi", "https://api.example.test/o.json?X-Amz-Signature=abc", "IMPORT_URL_SIGNED")]
    [InlineData("openapi", "https://api.example.test/o.json?token=abc", "IMPORT_URL_SIGNED")]
    [InlineData("openapi", "https://api.example.test/o.json?api_key=abc", "IMPORT_URL_SIGNED")]
    [InlineData("openapi", "http://api.example.test/o.json", "IMPORT_URL_INVALID")]
    [InlineData("openapi", "https://169.254.169.254/o.json", "IMPORT_URL_INVALID")]
    [InlineData("openapi", "https://127.0.0.1/o.json", "IMPORT_URL_INVALID")]
    [InlineData("openapi", "https://user:pw@api.example.test/o.json", "IMPORT_URL_INVALID")]
    [InlineData("soap", Url, "IMPORT_FORMAT_INVALID")]
    public async Task BadRequests_AreRefused_AndAudited(string format, string url, string code)
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Imports.RequestAsync(Request(url, format), default));

        Assert.Equal(code, refused.Code);
        Assert.DoesNotContain("example.test", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T;", ("@T", tenant)));
        Assert.Contains(maker.Audit.Events, e => e.Action == WizardAuditAction.DiscoveryRequested && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == code);
    }

    /// <summary>W16: one open job per user (409 IMPORT_ALREADY_OPEN); the limit of 10 per user per 10 minutes is a 429 with IMPORT_RATE_LIMITED.</summary>
    [Fact]
    public async Task Limits_OneOpen_AndTenPerTenMinutes()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var first = await maker.Imports.RequestAsync(Request(), default);

        var open = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Imports.RequestAsync(Request(), default));
        Assert.Equal("IMPORT_ALREADY_OPEN", open.Code);

        await ExecAsync("UPDATE connectors.SpecImportJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', SourceUrl = NULL WHERE JobId = @J;", ("@J", first.JobId));
        for (var i = 0; i < 9; i++)
        {
            await ExecAsync(
                "INSERT INTO connectors.SpecImportJobs (TenantId, RequestedBy, Format, Status, CompletedAt, OutcomeCode) VALUES (@T, @U, N'openapi', N'Completed', SYSUTCDATETIME(), N'OK');",
                ("@T", tenant), ("@U", maker.UserId));
        }

        var limited = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => maker.Imports.RequestAsync(Request(), default));
        Assert.Equal("IMPORT_RATE_LIMITED", limited.Code);
    }

    /// <summary>W16: a job is readable only by its requester and tenant (another user, another tenant: the same not-found); accepting a job that has not Completed is 409 IMPORT_NOT_READY; a viewer cannot request.</summary>
    [Fact]
    public async Task Job_IsPrivateToItsRequester()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (_, stranger, _) = await NewTenantAsync(FixedTestData.AcmeCorp);
        var job = await maker.Imports.RequestAsync(Request(), default);

        Assert.Equal(job.JobId, (await maker.Imports.GetAsync(job.JobId, default)).JobId);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => checker.Imports.GetAsync(job.JobId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => stranger.Imports.GetAsync(job.JobId, default));
        var notReady = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Imports.AcceptAsync(job.JobId, new ImportTarget(null, FixedTestData.UniqueName("k"), null, null, null), default));
        Assert.Equal("IMPORT_NOT_READY", notReady.Code);
        var viewer = ActAsWizard(maker.TenantId, UserFor(maker.TenantId, 6), new[] { "agents.view" });
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Imports.RequestAsync(Request(), default));
    }

    /// <summary>W16: a required audit failure removes the queued row (nothing is applied unaudited).</summary>
    [Fact]
    public async Task AuditDown_QueuesNothing()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        maker.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => maker.Imports.RequestAsync(Request(), default));

        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T;", ("@T", tenant)));
    }
}

/// <summary>Draft tools from a connection's operations.</summary>
public sealed class ConnectionDraftToolTests : SettingsTenantTests
{
    private static async Task<(Guid TenantId, WizardActor Maker, WizardActor Checker, WizardSaveResult Saved)> ApprovedAsync(string? scope = "invoke")
    {
        await ConnectorFrameworkSupport.EnsureDefinitionOperationAsync();
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(scope: scope, operations: new[] { Operation("list_vendors", "/vendors"), Operation("get_vendor", "/vendors/{id}") }), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        return (tenant, maker, checker, saved);
    }

    /// <summary>Tools can be generated only after the approval (a pin needs a Published version and an Active revision): 409 CONNECTION_NOT_APPROVED before, and nothing is created.</summary>
    [Fact]
    public async Task BeforeApproval_409()
    {
        await ConnectorFrameworkSupport.EnsureDefinitionOperationAsync();
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var before = await ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T;", ("@T", tenant));

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, null), default));

        Assert.Equal("CONNECTION_NOT_APPROVED", refused.Code);
        Assert.Equal(before, await ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T;", ("@T", tenant)));
    }

    /// <summary>Generating drafts: one read-only tool version per operation, pinned to the Published version and the connection, credential pointer copied from the connection, Draft (never published), a provider-safe name; the same operations again get numbered names.</summary>
    [Fact]
    public async Task Generates_DraftPinnedReadOnlyTools()
    {
        var (tenant, maker, _, saved) = await ApprovedAsync();

        var tools = await maker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, null), default);

        Assert.Equal(new[] { "get_vendor", "list_vendors" }, tools.Select(t => t.OperationKey).OrderBy(k => k).ToArray());
        Assert.All(tools, t => Assert.Matches("^[A-Za-z0-9_-]{1,64}$", t.Name));
        foreach (var tool in tools)
        {
            var version = (await maker.ToolActor.ToolReader.GetVersionsAsync(tenant, new[] { tool.ToolVersionId }, default)).Single();
            Assert.Equal((ToolSideEffect.ReadOnly, true, "Draft"), (version.SideEffect, version.IsDefinitionBacked, version.Status.ToString()));
            Assert.Equal((saved.DefinitionVersionId, saved.ConnectionId, tool.OperationKey), (version.ConnectorDefinitionVersionId, version.ConnectionId, version.DefinitionOperationKey));
            Assert.Equal(("HttpApi", "invoke"), (version.CredentialTargetType, version.CredentialScopeName));
        }

        var again = await maker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, new[] { "list_vendors" }), default);
        Assert.Single(again);
        Assert.NotEqual(tools.Single(t => t.OperationKey == "list_vendors").Name, again.Single().Name);
        Assert.Contains(maker.Audit.Events, e => e.Action == WizardAuditAction.ToolsGenerated && e.Count == 2);
    }

    /// <summary>Tool maker-checker is unchanged: the generator cannot publish a generated tool that has a credential scope; a different person with tools.publish can.</summary>
    [Fact]
    public async Task PublishStillNeedsASecondPerson()
    {
        var (tenant, _, checker, saved) = await ApprovedAsync();
        var tools = await checker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, new[] { "list_vendors" }), default);
        var version = (await checker.ToolActor.ToolReader.GetVersionsAsync(tenant, new[] { tools.Single().ToolVersionId }, default)).Single();

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => checker.ToolActor.Tools.PublishVersionAsync(version.ToolVersionId, version.RowVersion, default));
        var another = await AnotherAsync(checker, CheckerCodes);
        await another.ToolActor.Tools.PublishVersionAsync(version.ToolVersionId, version.RowVersion, default);

        Assert.Equal("Published", (await checker.ToolActor.ToolReader.GetVersionsAsync(tenant, new[] { version.ToolVersionId }, default)).Single().Status.ToString());
    }

    /// <summary>An unknown operation key is 400 OPERATION_UNKNOWN and creates nothing; a caller without tools.manage is refused; a foreign connection and a foreign project are the same not-found.</summary>
    [Fact]
    public async Task Refusals()
    {
        var (tenant, maker, _, saved) = await ApprovedAsync();
        var (otherTenant, other, _) = await NewTenantAsync(FixedTestData.AcmeCorp);
        var foreignProject = await CreateProjectAsync(otherTenant, other.UserId);
        var before = await ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T;", ("@T", tenant));

        var unknown = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, new[] { "no_such_op" }), default));
        var viewer = ActAsWizard(tenant, UserFor(tenant, 6), new[] { "agents.view", "connectors.manage" });
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, null), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => other.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, null), default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Tools.GenerateAsync(saved.ConnectionId, new DraftToolsRequest(foreignProject, new[] { "list_vendors" }), default));

        Assert.Equal("OPERATION_UNKNOWN", unknown.Code);
        Assert.Equal(before, await ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T;", ("@T", tenant)));
    }
}

/// <summary>W20: legacy definition-based connections and tools keep working.</summary>
public sealed class LegacyConnectionCompatibilityTests : SettingsTenantTests
{
    /// <summary>W20: a definition published and a connection activated through the OLD routes by a second person (the author cannot), a pinned tool saved and published: the contributor and submission machinery of the wizard does not get in the way.</summary>
    [Fact]
    public async Task OldRoutes_ActivateAndTheToolPublishes()
    {
        await ConnectorFrameworkSupport.EnsureDefinitionOperationAsync();
        var (tenant, maker, checker) = await ConnectorServiceSupport.NewTenantAsync(HeldTenant);
        var (definitionId, versionId) = await ConnectorServiceSupport.PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("legacy"), "d", ConnectorServiceSupport.Revision("invoke"), default);
        var draft = await checker.Connections.GetRevisionAsync(created.RevisionId, default);

        var authorWithPublish = ConnectorServiceSupport.ActAsConnector(tenant, maker.UserId, ConnectorServiceSupport.ConnectorAdminCodes);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => authorWithPublish.Connections.ActivateRevisionAsync(created.RevisionId, draft.RowVersion, default));
        await checker.Connections.ActivateRevisionAsync(created.RevisionId, draft.RowVersion, default);

        var detail = await checker.Connections.GetAsync(created.ConnectionId, default);
        Assert.Equal(created.RevisionId, detail.Connection.ActiveRevisionId);
        Assert.False(detail.Connection.DefinitionOwned);
        var author = ActAs(tenant, UserFor(tenant, 6), AuthorCodes);
        var approver = ActAs(tenant, UserFor(tenant, 7), ApproverCodes);
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("legacy"), "Reads users."), default);
        var toolVersion = await author.Tools.SaveDraftVersionAsync(toolId, new ToolDraft("HttpApi", "{}", "{}", ToolSideEffect.ReadOnly, null, null, null, new DefinitionPin(versionId, created.ConnectionId, "get_user", null)), default);
        var row = (await author.ToolReader.GetVersionsAsync(tenant, new[] { toolVersion }, default)).Single();
        await approver.Tools.PublishVersionAsync(toolVersion, row.RowVersion, default);
        Assert.Equal("Published", (await author.ToolReader.GetVersionsAsync(tenant, new[] { toolVersion }, default)).Single().Status.ToString());
    }

    /// <summary>W20: the legacy definition publish route still works for a definition the wizard does NOT own, and a legacy second revision activates through the old route; contributors are recorded by the trigger but the author-only rule is what legacy flows hit.</summary>
    [Fact]
    public async Task LegacyDefinitionPublish_AndSecondRevision_StillWork()
    {
        var (_, maker, checker) = await ConnectorServiceSupport.NewTenantAsync(HeldTenant);
        var (definitionId, _) = await ConnectorServiceSupport.PublishedDefinitionAsync(maker, checker);
        var (connectionId, firstRevision) = await ConnectorServiceSupport.ActiveConnectionAsync(maker, checker, definitionId, "invoke");

        var secondId = await maker.Connections.SaveDraftRevisionAsync(connectionId, ConnectorServiceSupport.Revision("invoke", "https://" + ConnectorServiceSupport.AllowedHost + "/v2"), default);
        var second = await checker.Connections.GetRevisionAsync(secondId, default);
        await checker.Connections.ActivateRevisionAsync(secondId, second.RowVersion, default);

        var detail = await checker.Connections.GetAsync(connectionId, default);
        Assert.Equal(secondId, detail.Connection.ActiveRevisionId);
        Assert.Equal("Superseded", detail.Revisions.Single(r => r.RevisionId == firstRevision).Status);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionDraftContributors WHERE RevisionId = @R AND UserId = @U;", ("@R", secondId), ("@U", maker.UserId)));
    }
}
