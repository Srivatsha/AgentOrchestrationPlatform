// File: MailboxWizardTests.cs
// Service-level proofs of the Mailbox side of the connection wizard (build-email-intake deliverable 1; threat model email-intake.md 5.2, EI-C01, EI-C09), over the REAL SQL
// stores of the test database (AGENTPLATFORM_TEST_DATABASE), one tenant and fresh users per test. The registered engines are a fixed stand-in (Mailbox with imap, and graph
// only when a test says so), so a Runner that wrote catalog rows into a shared test database cannot change an outcome:
//   * the card is "coming soon" until the Mailbox engine (imap) is registered;
//   * one save writes the owned definition (engine Mailbox, provider = protocol, no operations), its Draft version, the Draft revision (no base URL, target Mailbox) and
//     the details row together; refused details store nothing;
//   * graph is refused while the Runner has not enabled it;
//   * EngineManifestValidator's Mailbox rules (no operations, exact auth block, registered provider);
//   * the ONE approval: the author is refused, a second person approves, the details are in the revision hash (a change makes the old echo stale) and in the diff;
//   * no credential scope cannot be submitted.

using System.Text.Json;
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

/// <summary>The engines a test registers: HttpApi always; Mailbox with the given providers (none: not registered).</summary>
internal sealed class MailboxEngines : IRegisteredEngineSource
{
    private readonly string[] _providers;

    /// <summary>Creates the source.</summary>
    /// <param name="providers">The Mailbox providers (empty: the engine is not registered).</param>
    public MailboxEngines(params string[] providers) => _providers = providers;

    /// <inheritdoc/>
    public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, IReadOnlySet<string>> { ["HttpApi"] = new HashSet<string> { "generic" } };
        if (_providers.Length > 0)
        {
            map["Mailbox"] = new HashSet<string>(_providers);
        }

        return Task.FromResult(new RegisteredEngines(map));
    }
}

/// <summary>One caller with the wizard and approval services and the Mailbox type.</summary>
internal sealed record MailboxActor(Guid TenantId, Guid UserId, IConnectionWizardService Wizard, IConnectionApprovalService Approvals);

/// <summary>Builders for the mailbox wizard tests.</summary>
internal static class MailboxWizardSupport
{
    /// <summary>The demo scope the migration lists for target type Mailbox.</summary>
    public const string Scope = "mailbox-intake";

    /// <summary>Builds the real services for a caller.</summary>
    public static MailboxActor Act(Guid tenantId, Guid userId, IEnumerable<string> codes, params string[] providers)
    {
        var guard = GuardFor(tenantId, userId, codes.ToArray());
        var connections = new SqlConnectionStore(ConnectionString);
        var engines = new MailboxEngines(providers);
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration(), new MailboxConnectionTypeRegistration() });
        return new MailboxActor(
            tenantId, userId,
            new ConnectionWizardService(new SqlConnectionWizardStore(ConnectionString), connections, engines, validator, types, Policy, guard, NullLogger<ConnectionWizardService>.Instance),
            new ConnectionApprovalService(new SqlConnectionApprovalStore(ConnectionString), connections, engines, validator, Policy, guard, NullLogger<ConnectionApprovalService>.Instance, new RecordingWizardAudit()));
    }

    /// <summary>A fresh tenant with a maker and a checker.</summary>
    public static async Task<(MailboxActor Maker, MailboxActor Checker)> NewTenantAsync(params string[] providers)
    {
        var tenant = await CreateTenantAsync();
        return (Act(tenant, await CreateUserAsync(), ConnectionWizardSupport.MakerCodes, providers), Act(tenant, await CreateUserAsync(), ConnectionWizardSupport.CheckerCodes, providers));
    }

    /// <summary>IMAP details.</summary>
    public static MailboxDetailsInput Imap(string server = "imap.example.test", int? port = 993, string? security = "implicitTls") => new("imap", server, port, security, null);

    /// <summary>A save request for a mailbox connection.</summary>
    public static WizardSaveRequest Save(string? name = null, Guid? connectionId = null, string? scope = Scope, MailboxDetailsInput? details = null) =>
        new(connectionId, MailboxConnectionTypeRegistration.TypeKey, name ?? "mbx-" + Guid.NewGuid().ToString("N")[..10], "Supplier invoices", string.Empty,
            scope is null ? null : "Mailbox", scope, null, null, null, null, null, Mailbox: details ?? Imap());
}

/// <summary>The Mailbox wizard: card, save, manifest rules, approval.</summary>
public sealed class MailboxWizardTests
{
    /// <summary>The mailbox card is "coming soon" until a Runner registers the Mailbox engine with imap, then available; a save before that is refused.</summary>
    [Fact]
    public async Task MailboxCard_AvailableOnlyWhenTheEngineIsRegistered()
    {
        var (without, _) = await MailboxWizardSupport.NewTenantAsync();
        var (with, _) = await MailboxWizardSupport.NewTenantAsync("imap");

        Assert.Equal("comingSoon", (await without.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "mailbox").Status);
        var card = (await with.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "mailbox");
        Assert.Equal("available", card.Status);
        Assert.Equal("Mailbox", card.Engine);
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => without.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(), default));
        Assert.Equal("CONNECTION_TYPE_NOT_AVAILABLE", refused.Code);
    }

    /// <summary>One save writes definition (engine Mailbox, provider imap, icon mail), Draft version (no operations), revision (no base URL, no parameters, target Mailbox) and details.</summary>
    [Fact]
    public async Task Save_CreatesDefinitionRevisionAndDetailsTogether()
    {
        var (maker, _) = await MailboxWizardSupport.NewTenantAsync("imap");

        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(details: MailboxWizardSupport.Imap(port: null, security: null)), default);

        Assert.True(saved.Created);
        Assert.Equal("Mailbox|imap|mail", await TextAsync("SELECT CONCAT(EngineType, N'|', Provider, N'|', IconKey) FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D AND OwnerConnectionId = @C;", ("@D", saved.DefinitionId), ("@C", saved.ConnectionId)));
        Assert.Equal("mailbox:details|{}|Mailbox|mailbox-intake|Draft", await TextAsync("SELECT CONCAT(BaseUrl, N'|', ParametersJson, N'|', CredentialTargetType, N'|', CredentialScopeName, N'|', Status) FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("imap|imap.example.test|993|implicitTls|", await TextAsync("SELECT CONCAT(Protocol, N'|', ServerName, N'|', Port, N'|', SecurityMode, N'|', MailboxAddress) FROM connectors.MailboxConnectionDetails WHERE RevisionId = @R AND TenantId = @T;", ("@R", saved.RevisionId), ("@T", maker.TenantId)));
        using var manifest = JsonDocument.Parse(await TextAsync("SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V AND Status = N'Draft';", ("@V", saved.DefinitionVersionId)) ?? "{}");
        Assert.Equal("Mailbox", manifest.RootElement.GetProperty("engine").GetString());
        Assert.Equal("imap", manifest.RootElement.GetProperty("provider").GetString());
        Assert.Equal(0, manifest.RootElement.GetProperty("operations").GetArrayLength());
    }

    /// <summary>EI-C01/EI-C09: refused details (no details, bad server, plaintext security, bad port, graph while the Runner has not enabled it) store nothing.</summary>
    [Fact]
    public async Task Details_Refused_AndNothingStored()
    {
        var (maker, _) = await MailboxWizardSupport.NewTenantAsync("imap");
        var name = "refused-" + Guid.NewGuid().ToString("N")[..8];
        var cases = new (MailboxDetailsInput? Input, string Code)[]
        {
            (null, "DETAILS_REQUIRED"),
            (MailboxWizardSupport.Imap(server: "imap example/test"), "SERVER_INVALID"),
            (MailboxWizardSupport.Imap(security: "none"), "SECURITY_INVALID"),
            (MailboxWizardSupport.Imap(port: 70000), "PORT_INVALID"),
            (new MailboxDetailsInput("pop3", "pop.example.test", 995, null, null), "PROTOCOL_INVALID"),
            (new MailboxDetailsInput("graph", null, null, null, "ap@example.test"), "PROTOCOL_NOT_AVAILABLE"),
        };

        foreach (var (input, code) in cases)
        {
            var request = MailboxWizardSupport.Save(name) with { Mailbox = input };
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(request, default));
            Assert.Contains(refused.Details!, d => d.Code == code);
            Assert.DoesNotContain(refused.Details!, d => d.Message.Contains("example", StringComparison.Ordinal));
        }

        Assert.Equal(0, await DefinitionCountAsync(maker.TenantId, name));
    }

    /// <summary>Graph is accepted once the Runner registers it: the definition's provider is graph and the details hold only the mailbox address and port 443.</summary>
    [Fact]
    public async Task Graph_AcceptedWhenRegistered()
    {
        var (maker, _) = await MailboxWizardSupport.NewTenantAsync("imap", "graph");

        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save() with { Mailbox = new MailboxDetailsInput("graph", "ignored.example.test", 993, "startTls", "ap@example.test") }, default);

        Assert.Equal("graph", await TextAsync("SELECT Provider FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", ("@D", saved.DefinitionId)));
        Assert.Equal("graph||443||ap@example.test", await TextAsync("SELECT CONCAT(Protocol, N'|', ServerName, N'|', Port, N'|', SecurityMode, N'|', MailboxAddress) FROM connectors.MailboxConnectionDetails WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }

    /// <summary>The Mailbox manifest rules: the built manifest passes; an operation, an extra auth member, an unregistered provider, an unknown member or a missing engine registration are refused with masked paths.</summary>
    [Fact]
    public void EngineManifestValidator_MailboxRules()
    {
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var imapOnly = new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>> { ["Mailbox"] = new HashSet<string> { "imap" } });
        var none = new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>> { ["HttpApi"] = new HashSet<string> { "generic" } });
        var good = new MailboxConnectionTypeRegistration().BuildManifest(new ConnectionManifestInput("AP inbox", "invoices", null, Array.Empty<WizardOperation>()));
        Assert.True(validator.Validate(good, imapOnly, "Mailbox", "imap").IsValid);
        Assert.True(validator.Validate(good, imapOnly).IsValid);

        string Mutate(string from, string to) => good.Replace(from, to, StringComparison.Ordinal);
        var cases = new (string Manifest, RegisteredEngines Engines, string Code)[]
        {
            (Mutate("\"operations\":[]", "\"operations\":[{\"key\":\"x\"}]"), imapOnly, "OPERATIONS_NOT_ALLOWED"),
            (Mutate("{\"type\":\"mailbox\"}", "{\"type\":\"mailbox\",\"password\":\"p\"}"), imapOnly, "AUTH_INVALID"),
            (Mutate("\"provider\":\"imap\"", "\"provider\":\"graph\""), imapOnly, "PROVIDER_NOT_AVAILABLE"),
            (Mutate("\"version\":\"1.0.0\"", "\"version\":\"1.0.0\",\"baseUrl\":\"https://x\""), imapOnly, "UNKNOWN_PROPERTY"),
            (good, none, "ENGINE_NOT_AVAILABLE"),
            ("not json", imapOnly, "MANIFEST_NOT_JSON"),
        };
        foreach (var (manifest, engines, code) in cases)
        {
            var result = validator.Validate(manifest, engines, "Mailbox", "imap");
            Assert.Contains(result.Errors, e => e.Code == code);
            Assert.DoesNotContain(result.Errors, e => e.Message.Contains("password", StringComparison.Ordinal) || e.Path.Contains("password", StringComparison.Ordinal));
        }

        Assert.Contains(validator.Validate(good, imapOnly, "Mailbox", "graph").Errors, e => e.Code == "PROVIDER_MISMATCH");
    }

    /// <summary>The ONE approval: the author is refused, the details are in the revision hash (a new save makes the old echo stale), the diff shows them, a second person activates it.</summary>
    [Fact]
    public async Task Approval_SecondPersonOnly_DetailsInTheHashAndDiff()
    {
        var (maker, checker) = await MailboxWizardSupport.NewTenantAsync("imap");
        var content = new ConnectionRevisionContent("mailbox:details", "{}", "Mailbox", MailboxWizardSupport.Scope, 1000);
        var a = new MailboxDetailsRecord("imap", "imap.example.test", 993, "implicitTls", null);
        Assert.NotEqual(ConnectionHashes.Revision(content, null, a), ConnectionHashes.Revision(content, null, a with { Server = "other.example.test" }));
        Assert.NotEqual(ConnectionHashes.Revision(content, null, a), ConnectionHashes.Revision(content, null, a with { Security = "startTls", Port = 143 }));
        Assert.Equal(ConnectionHashes.Revision(content), ConnectionHashes.Revision(content, null, null));

        var name = "mbx-" + Guid.NewGuid().ToString("N")[..10];
        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(name), default);
        var first = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var firstView = await checker.Approvals.GetAsync(first.SubmissionId, default);

        // A changed server after the submission: the old echo cannot be approved.
        await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(name, saved.ConnectionId, details: MailboxWizardSupport.Imap(server: "imap2.example.test")), default);
        var stale = await Assert.ThrowsAnyAsync<Exception>(() => checker.Approvals.ApproveAsync(first.SubmissionId, firstView.RevisionRowVersion, EchoOf(firstView), default));
        Assert.True(stale is AgentCatalogConflictException or AgentCatalogPreconditionRequiredException, stale.GetType().Name);

        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var author = MailboxWizardSupport.Act(maker.TenantId, maker.UserId, ConnectionWizardSupport.CheckerCodes, "imap");
        var authorView = await author.Approvals.GetAsync(submission.SubmissionId, default);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => author.Approvals.ApproveAsync(submission.SubmissionId, authorView.RevisionRowVersion, EchoOf(authorView), default));

        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Contains(view.Revision, c => c.Field == "server" && c.After == "imap2.example.test");
        Assert.Contains(view.Revision, c => c.Field == "security" && c.After == "implicitTls");
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Published", await TextAsync("SELECT TOP (1) Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D ORDER BY VersionNumber DESC;", ("@D", saved.DefinitionId)));
    }

    /// <summary>A mailbox connection without its vault login (credential scope) cannot be submitted.</summary>
    [Fact]
    public async Task Submit_WithoutCredentialScope_Refused()
    {
        var (maker, _) = await MailboxWizardSupport.NewTenantAsync("imap");
        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(scope: null), default);

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Approvals.SubmitAsync(saved.ConnectionId, default));

        Assert.Contains(refused.Details!, d => d.Code == "CREDENTIAL_REQUIRED");
    }
}
