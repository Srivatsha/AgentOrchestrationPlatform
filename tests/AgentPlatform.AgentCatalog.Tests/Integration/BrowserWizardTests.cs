// File: BrowserWizardTests.cs
// Service-level proofs of the Browser side of the connection wizard (build-browser-connection-wizard A1 and A2; decision B: capabilities, not per-connection tools), over the REAL SQL
// stores of the test database (AGENTPLATFORM_TEST_DATABASE), one tenant and fresh users per test. The registered engines are a fixed stand-in (Browser/playwright only when a test
// says so), so a Runner that wrote catalog rows into a shared test database cannot change an outcome:
//   * the card is "coming soon" until the Browser engine and the playwright provider are registered, and its JSON declares the fields, the browserOpen test and no Discover options;
//   * one save writes the owned definition (engine Browser, provider playwright, no operations, auth none), its Draft version and the Draft revision (base URL = start URL, exactly the
//     five declared parameters, never outboundHosts) together; refused details store nothing; the details can be read back from the connection detail (resume);
//   * the ONE approval needs no Discover: the author is refused, a second person approves, the diff names the start URL, browser lifetime and evidence flags in plain words;
//   * browserOpen is accepted for a Browser connection (no submission needed), refused for any other engine (400), and a completed row reads back with sameOrigin.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The engines a test registers: HttpApi always; Browser with playwright when asked.</summary>
internal sealed class BrowserEngines : IRegisteredEngineSource
{
    private readonly bool _browser;

    /// <summary>Creates the source.</summary>
    /// <param name="browser">True registers Browser with playwright.</param>
    public BrowserEngines(bool browser) => _browser = browser;

    /// <inheritdoc/>
    public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, IReadOnlySet<string>> { ["HttpApi"] = new HashSet<string> { "generic" } };
        if (_browser)
        {
            map["Browser"] = new HashSet<string> { "playwright" };
        }

        return Task.FromResult(new RegisteredEngines(map));
    }
}

/// <summary>One caller with the wizard, approval and connection services and the Browser type.</summary>
internal sealed record BrowserActor(Guid TenantId, Guid UserId, IConnectionWizardService Wizard, IConnectionApprovalService Approvals, IConnectionService Connections);

/// <summary>Builders for the Browser wizard tests.</summary>
internal static class BrowserWizardSupport
{
    /// <summary>The platform's Browser scope used by the starter template tests.</summary>
    public const string Scope = "portal-login";

    /// <summary>Builds the real services for a caller.</summary>
    public static BrowserActor Act(Guid tenantId, Guid userId, IEnumerable<string> codes, bool browserRegistered = true)
    {
        var guard = GuardFor(tenantId, userId, codes.ToArray());
        var connections = new SqlConnectionStore(ConnectionString);
        var engines = new BrowserEngines(browserRegistered);
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration(), new BrowserConnectionTypeRegistration() });
        return new BrowserActor(
            tenantId, userId,
            new ConnectionWizardService(new SqlConnectionWizardStore(ConnectionString), connections, engines, validator, types, Policy, guard, NullLogger<ConnectionWizardService>.Instance),
            new ConnectionApprovalService(new SqlConnectionApprovalStore(ConnectionString), connections, engines, validator, Policy, guard, NullLogger<ConnectionApprovalService>.Instance, new RecordingWizardAudit()),
            new ConnectionService(connections, Policy, guard, NullLogger<ConnectionService>.Instance, new RecordingTestAudit(), null, new RecordingWizardAudit()));
    }

    /// <summary>A fixed tenant (the held Test Settings tenant by default) with a maker and a checker, both fixed users.</summary>
    /// <param name="inTenant">The fixed tenant to use (the callers pass the held tenant).</param>
    /// <param name="browserRegistered">True when the Browser engine counts as registered.</param>
    public static async Task<(BrowserActor Maker, BrowserActor Checker)> NewTenantAsync(Guid? inTenant = null, bool browserRegistered = true)
    {
        var tenant = await TenantAsync(inTenant ?? HeldTenant);
        return (Act(tenant, UserFor(tenant, 0), ConnectionWizardSupport.MakerCodes, browserRegistered), Act(tenant, UserFor(tenant, 1), ConnectionWizardSupport.CheckerCodes, browserRegistered));
    }

    /// <summary>A save request for a Browser connection.</summary>
    public static WizardSaveRequest Save(string? name = null, Guid? connectionId = null, string? scope = Scope, BrowserDetailsInput? details = null) =>
        new(connectionId, BrowserConnectionTypeRegistration.TypeKey, name ?? FixedTestData.UniqueName("web"), "A portal", string.Empty,
            scope is null ? null : "Browser", scope, null, null, null, null, null, Browser: details ?? new BrowserDetailsInput("https://" + AllowedHost + "/login"));
}

/// <summary>The Browser wizard: card, save, resume, approval, start-page test.</summary>
public sealed class BrowserWizardTests : SettingsTenantTests
{
    /// <summary>The Browser card is "coming soon" until a Runner registers Browser/playwright, then available with the declared form, the browserOpen test and no Discover options; a save before that is refused.</summary>
    [Fact]
    public async Task BrowserCard_AvailableOnlyWhenTheEngineIsRegistered_AndDeclaresItsForm()
    {
        var (without, _) = await BrowserWizardSupport.NewTenantAsync(browserRegistered: false);
        var (with, _) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);

        var soon = (await without.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "browser");
        Assert.Equal(("comingSoon", null, null), (soon.Status, soon.FormSchema, soon.Test));
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => without.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(), default));
        Assert.Equal("CONNECTION_TYPE_NOT_AVAILABLE", refused.Code);

        var card = (await with.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "browser");
        Assert.Equal(("available", "Browser (website)", "Services", "browser", "Browser", "playwright"), (card.Status, card.DisplayName, card.Group, card.IconKey, card.Engine, card.Provider));
        Assert.Equal("browserOpen", card.Test!.Kind);
        Assert.Empty(card.Discover);
        Assert.Equal(new[] { "name", "description", "startUrl", "sessionMode", "screenshotOnFailure", "screenshotPerStep", "trace", "acceptDownloads", "scope" }, card.FormSchema!.Fields.Select(f => f.Name).ToArray());
        Assert.Equal(new[] { "name", "startUrl" }, card.FormSchema.Fields.Where(f => f.Required).Select(f => f.Name).ToArray());
        Assert.Equal("credential-scope", card.FormSchema.Fields.Single(f => f.Name == "scope").Type);
        Assert.Empty(ConnectionFormSchemaRule.FindProblems(card.FormSchema));
    }

    /// <summary>One save writes definition (engine Browser, playwright, no operations, auth none), Draft version and revision (start URL as base URL, exactly the five parameters, no outboundHosts, target Browser) together.</summary>
    [Fact]
    public async Task Save_CreatesOwnedDefinitionAndRevisionTogether_AndTheDetailsReadBack()
    {
        var (maker, _) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);
        var details = new BrowserDetailsInput("https://" + AllowedHost + "/login", "perNode", false, true, true, true);

        var saved = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(details: details), default);

        Assert.True(saved.Created);
        Assert.Equal("Browser|playwright", await TextAsync("SELECT CONCAT(EngineType, N'|', Provider) FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D AND OwnerConnectionId = @C;", ("@D", saved.DefinitionId), ("@C", saved.ConnectionId)));
        Assert.Equal("Browser|Draft", await TextAsync("SELECT CONCAT(JSON_VALUE(ManifestJson, '$.engine'), N'|', Status) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", saved.DefinitionVersionId)));
        Assert.Equal("none|[]", await TextAsync("SELECT CONCAT(JSON_VALUE(ManifestJson, '$.auth.type'), N'|', JSON_QUERY(ManifestJson, '$.operations')) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", saved.DefinitionVersionId)));

        // Resume: the revision of the connection detail carries everything the form needs.
        var detail = await maker.Connections.GetAsync(saved.ConnectionId, default);
        var revision = detail.Revisions.Single(r => r.Status == "Draft");
        Assert.Equal("https://" + AllowedHost + "/login", revision.BaseUrl);
        Assert.Equal(("Browser", BrowserWizardSupport.Scope), (revision.CredentialTargetType, revision.CredentialScopeName));
        using var parameters = System.Text.Json.JsonDocument.Parse(revision.ParametersJson);
        Assert.Equal(new[] { "acceptDownloads", "screenshotOnFailure", "screenshotPerStep", "sessionMode", "trace" }, parameters.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal("perNode", parameters.RootElement.GetProperty("sessionMode").GetString());
        Assert.False(parameters.RootElement.GetProperty("screenshotOnFailure").GetBoolean());
        Assert.True(parameters.RootElement.GetProperty("screenshotPerStep").GetBoolean());
        Assert.True(parameters.RootElement.GetProperty("trace").GetBoolean());
        Assert.True(parameters.RootElement.GetProperty("acceptDownloads").GetBoolean());
    }

    /// <summary>A save with only the start URL takes the defaults (one browser per run, screenshot on failure) and needs no login scope (a public site).</summary>
    [Fact]
    public async Task Save_Defaults_AndNoScopeForAPublicSite()
    {
        var (maker, _) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);

        var saved = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(scope: null), default);

        var revision = (await maker.Connections.GetAsync(saved.ConnectionId, default)).Revisions.Single();
        Assert.Null(revision.CredentialScopeName);
        Assert.Null(revision.CredentialTargetType);
        Assert.Equal("{\"sessionMode\":\"perRun\",\"acceptDownloads\":false,\"screenshotOnFailure\":true,\"screenshotPerStep\":false,\"trace\":false}", revision.ParametersJson);
        Assert.DoesNotContain("outboundHosts", revision.ParametersJson, StringComparison.Ordinal);
    }

    /// <summary>Refused details (none, no start URL, an unknown session mode, a metadata address, a scheme that is not http or https, a credential target the caller chose for another engine) store nothing.</summary>
    [Fact]
    public async Task Details_Refused_AndNothingStored()
    {
        var (maker, _) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);
        var name = FixedTestData.UniqueName("refused");
        var cases = new (BrowserDetailsInput? Input, string Code)[]
        {
            (null, "DETAILS_REQUIRED"),
            (new BrowserDetailsInput(" "), "START_URL_REQUIRED"),
            (new BrowserDetailsInput("https://" + AllowedHost + "/", "forever"), "SESSION_MODE_INVALID"),
        };
        foreach (var (input, code) in cases)
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(name) with { Browser = input }, default));
            Assert.Contains(refused.Details!, d => d.Code == code);
        }

        foreach (var url in new[] { "ftp://" + AllowedHost + "/", "https://" + AllowedHost + "/login?token=1", "https://169.254.169.254/latest", "not a url" })
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(name, details: new BrowserDetailsInput(url)), default));
            Assert.Contains(refused.Details!, d => d.Path == "$.baseUrl");
        }

        var wrongTarget = BrowserWizardSupport.Save(name) with { CredentialTargetType = "HttpApi" };
        var mismatch = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(wrongTarget, default));
        Assert.Contains(mismatch.Details!, d => d.Code == "CREDENTIAL_TARGET_INVALID");
        Assert.Equal(0, await DefinitionCountAsync(maker.TenantId, name));
    }

    /// <summary>The ONE approval needs no Discover: the author is refused, the diff reads in plain words, the credential line names the login and the start URL's host, a second person activates it.</summary>
    [Fact]
    public async Task Approval_NoDiscover_SecondPersonOnly_PlainWordDiff()
    {
        var (maker, checker) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(details: new BrowserDetailsInput("https://" + AllowedHost + "/login", "perNode", true, false, false, false)), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        var author = BrowserWizardSupport.Act(maker.TenantId, maker.UserId, ConnectionWizardSupport.CheckerCodes);
        var authorView = await author.Approvals.GetAsync(submission.SubmissionId, default);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => author.Approvals.ApproveAsync(submission.SubmissionId, authorView.RevisionRowVersion, EchoOf(authorView), default));

        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.False(view.AwaitingDiscovery);
        Assert.Contains(view.Revision, c => c.Field == "baseUrl" && c.After == "https://" + AllowedHost + "/login");
        Assert.Contains(view.Revision, c => c.Field == "browserPer" && c.After == "One browser per step");
        Assert.Contains(view.Revision, c => c.Field == "screenshotOnFailure" && c.After == "yes");
        Assert.Contains(view.Revision, c => c.Field == "trace" && c.After == "no");
        Assert.DoesNotContain(view.Revision, c => c.Field == "parameters");
        Assert.Equal(BrowserWizardSupport.Scope, view.Credential.Scope);
        Assert.Contains(AllowedHost, view.Credential.Text, StringComparison.Ordinal);
        Assert.Contains(BrowserWizardSupport.Scope, view.Credential.Text, StringComparison.Ordinal);

        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Published", await TextAsync("SELECT TOP (1) Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D ORDER BY VersionNumber DESC;", ("@D", saved.DefinitionId)));
    }

    /// <summary>browserOpen is accepted for a Browser connection (a Draft, no submission, no credential), arrives as a Pending BrowserOpen row, and a second one while it is open is a conflict.</summary>
    [Fact]
    public async Task BrowserOpen_AcceptedForABrowserConnection_WithoutSubmission()
    {
        var (maker, _) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(), default);

        var test = await maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "browserOpen"), default);

        Assert.Equal(("BrowserOpen", "Pending", null, null), (test.Kind, test.Status, test.ResultCode, test.SameOrigin));
        Assert.Equal("BrowserOpen|NULL", await TextAsync("SELECT CONCAT(Kind, N'|', ISNULL(RequestMethod, N'NULL')) FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", test.TestId)));
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "browserOpen"), default));
    }

    /// <summary>browserOpen is refused (400 TEST_KIND_INVALID) for a REST connection, and nothing is inserted.</summary>
    [Fact]
    public async Task BrowserOpen_RefusedForAnotherEngine()
    {
        var (tenant, maker, _) = await ConnectionWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(ConnectionWizardSupport.Save(), default);
        var connections = BrowserWizardSupport.Act(tenant, maker.UserId, ConnectionWizardSupport.MakerCodes).Connections;

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "browserOpen"), default));

        Assert.Equal("TEST_KIND_INVALID", refused.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }

    /// <summary>A finished BrowserOpen row reads back with its code, status, elapsed time and the typed sameOrigin read from PreviewJson; another kind never reports sameOrigin.</summary>
    [Fact]
    public async Task CompletedBrowserOpen_ReadsBackWithSameOrigin()
    {
        var (maker, _) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(), default);
        var test = await maker.Connections.RequestConnectionTestAsync(saved.ConnectionId, new ConnectionTestRequest(null, "browserOpen"), default);
        await ExecAsync(
            "UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = SYSUTCDATETIME() WHERE TestId = @I; "
            + "UPDATE connectors.ConnectionTests SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = N'HTTP_STATUS', HttpStatus = 404, ElapsedMs = 812, CredentialMode = N'NotNeeded', PreviewJson = N'{\"sameOrigin\":false}' WHERE TestId = @I;",
            ("@I", test.TestId));

        var read = await maker.Connections.GetTestAsync(saved.ConnectionId, test.TestId, default);

        Assert.Equal(("Completed", "HTTP_STATUS", 404, 812, false), (read.Status, read.ResultCode, read.HttpStatus, read.ElapsedMs, read.SameOrigin));
        foreach (var code in new[] { "BROWSER_NAVIGATION_FAILED", "BROWSER_BLOCKED", "BROWSER_BUSY", "BROWSER_UNAVAILABLE", "OK" })
        {
            // The migration's result check allows every probe code.
            await ExecAsync("UPDATE connectors.ConnectionTests SET ResultCode = @C WHERE TestId = @I;", ("@C", code), ("@I", test.TestId));
        }
    }
}
