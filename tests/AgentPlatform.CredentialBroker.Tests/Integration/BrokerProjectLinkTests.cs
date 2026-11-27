// File: BrokerProjectLinkTests.cs
// Host-level proofs of build-project-connections A4 (D4 and D9) over the REAL Credential Broker host, the REAL link reader and the REAL run reader on the test database named by
// AGENTPLATFORM_TEST_DATABASE (migrations 0069 and 0070 applied), with a Development vault holding a DIFFERENT marker value for every login, so the secret that comes back says which vault entry
// was read:
//   * one connection, two projects, two links: each project's run is issued ITS link's login (the response, the lease record, the legacy audit row and the platform trail carry the ISSUED pair, the
//     link id and revision id; the trail also the requested pair);
//   * a project with no link, a removed link, a link with only a Pending change: ProjectNotLinked / the old login; a run outside a project uses ONLY the NULL-project link, never "any link";
//   * a Selected link: an unlisted or missing operation key is OperationNotAllowed, a listed one is granted; an All link ignores the key; an oversized key is a 400;
//   * a carried-over link (the connection's own pair) issues exactly the requested pair;
//   * SE-P01: a pair registered to ANOTHER project, forged into a link row, is LinkLoginInvalid (a shared asset's registered tenant pair and an unregistered pair are issued);
//   * SE-P02: a connection-less lease for a link-only pair is HostBindingRequired;
//   * SE-P07: a link whose login is a pair the connection replaced is LinkLoginInvalid;
//   * an email intake cycle is issued its project's link login and is denied ProjectNotLinked without a link; a connection test's probe lease still uses the connection's own login;
//   * the real run reader returns the run's project (null outside a project) and the real link reader reads fresh facts.
// The 403 bodies carry a fixed detail and a code, never a pair, a link id or a project id (SE-P12); no vault marker reaches any audit column.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

using Xunit;

/// <summary>Seeds one tenant with three projects, a run in each and the vault values the link tests read.</summary>
public sealed class ProjectLinkFixture : IAsyncLifetime
{
    /// <summary>The connection's own pair (the one runs request).</summary>
    public static readonly CredentialScope Own = ProbeTestData.Scope;

    /// <summary>The login of project A's link.</summary>
    public const string LoginA = "login-a";

    /// <summary>The login of project B's link.</summary>
    public const string LoginB = "login-b";

    /// <summary>A pair registered to another project (the forged-link case).</summary>
    public const string OtherProjectLogin = "login-other-project";

    /// <summary>A pair that is only ever used by a link.</summary>
    public const string LinkOnly = "login-link-only";

    /// <summary>The vault marker of a scope name: every login holds a different value.</summary>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>The marker.</returns>
    public static string Marker(string scopeName) => "VALUE-" + scopeName + "-5521";

    /// <summary>The ungrouped run (workflow outside a project) and the tenant.</summary>
    public SeededRun Base { get; private set; } = default!;

    /// <summary>A run of project A's workflow.</summary>
    public SeededRun RunA { get; private set; } = default!;

    /// <summary>A run of project B's workflow.</summary>
    public SeededRun RunB { get; private set; } = default!;

    /// <summary>A run of project C's workflow (never linked).</summary>
    public SeededRun RunC { get; private set; } = default!;

    /// <summary>A run that also declares the link-only pair (for the connection-less lease).</summary>
    public SeededRun RunDeclaring { get; private set; } = default!;

    /// <summary>Project A.</summary>
    public Guid ProjectA { get; private set; }

    /// <summary>Project B.</summary>
    public Guid ProjectB { get; private set; }

    /// <summary>Project C.</summary>
    public Guid ProjectC { get; private set; }

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Base = await BrokerTestData.SeedRunAsync(900, "Running", Own);
        ProjectA = await LinkTestData.SeedProjectAsync(Base.TenantId);
        ProjectB = await LinkTestData.SeedProjectAsync(Base.TenantId);
        ProjectC = await LinkTestData.SeedProjectAsync(Base.TenantId);
        RunA = await LinkTestData.SeedProjectRunAsync(Base, ProjectA, Own);
        RunB = await LinkTestData.SeedProjectRunAsync(Base, ProjectB, Own);
        RunC = await LinkTestData.SeedProjectRunAsync(Base, ProjectC, Own);
        RunDeclaring = await LinkTestData.SeedProjectRunAsync(Base, null, Own, new CredentialScope("HttpApi", LinkOnly));
        await HostBindingData.EnsureCatalogScopeAsync(IntakeLeaseData.Scope);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var name in new[] { Own.ScopeName, LoginA, LoginB, OtherProjectLogin, LinkOnly, "login-old", "login-new" })
            {
                builder.UseSetting($"Secrets:Development:credentials/{Base.TenantId:D}/HttpApi/{name}", "{\"apiKey\":\"" + Marker(name) + "\"}");
            }

            foreach (var name in new[] { IntakeLeaseData.Scope.ScopeName, "mailbox-b" })
            {
                builder.UseSetting($"Secrets:Development:credentials/{Base.TenantId:D}/Mailbox/{name}", "{\"username\":\"ap@example.test\",\"password\":\"" + Marker(name) + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
        });
        Client = Factory.CreateClient();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Client.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>Project link decisions of the Broker, over the real host and the real readers.</summary>
public sealed class BrokerProjectLinkTests : IClassFixture<ProjectLinkFixture>
{
    private const string Destination = "https://link.example.test/v1";

    private readonly ProjectLinkFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerProjectLinkTests(ProjectLinkFixture fixture) => _f = fixture;

    /// <summary>Seeds a fresh Active connection with the connection's own pair and NO link.</summary>
    private async Task<Guid> NewConnectionAsync(CredentialScope? scope = null)
    {
        var test = await ProbeTestData.SeedTestAsync(_f.Base.TenantId, revisionStatus: "Active", baseUrl: Destination, scope: scope);
        return await HostBindingData.ActivateConnectionWithoutLinkAsync(test);
    }

    /// <summary>Seeds a fresh Running run of a new workflow in a project (so a test can count its own audit and lease rows).</summary>
    private Task<SeededRun> FreshRunAsync(Guid? project) => LinkTestData.SeedProjectRunAsync(_f.Base, project, ProjectLinkFixture.Own);

    /// <summary>Requests a run lease; returns the response.</summary>
    private async Task<HttpResponseMessage> LeaseAsync(SeededRun run, Guid? connectionId, string scopeName = "probe-key", string? operationKey = null, string targetType = "HttpApi")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId = run.RunId, targetType, scopeName, connectionId, operationKey }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(run.TenantId) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>Reads (scopeName, secret value) from a granted lease response.</summary>
    private static async Task<(string Scope, string Value, Guid? LinkId, Guid? RevisionId, Guid LeaseId)> GrantedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        var secret = root.GetProperty("secret");
        var value = secret.TryGetProperty("apiKey", out var apiKey) ? apiKey.GetString()! : secret.GetProperty("password").GetString()!;
        Guid? Link(string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetGuid() : null;
        return (root.GetProperty("scopeName").GetString()!, value, Link("linkId"), Link("linkRevisionId"), root.GetProperty("leaseId").GetGuid());
    }

    /// <summary>Asserts the request passed every policy check: it is not a denial, or the only denial is LOGIN_NOT_IN_VAULT (the vault holds no value for the pair; revision 3, SE-R05).</summary>
    private static async Task PassedPolicyAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("LOGIN_NOT_IN_VAULT", body.RootElement.GetProperty("code").GetString());
        }
    }

    /// <summary>Asserts a 403 with the given code and returns the raw body text.</summary>
    private static async Task<string> DeniedAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        return text;
    }

    /// <summary>Reads the platform audit events of a run's lease requests: (type, reason, scope column, linkId, linkRevisionId, requested scope).</summary>
    private static async Task<List<(string Type, string? Reason, string? Scope, string? LinkId, string? RevisionId, string? Requested)>> TrailAsync(Guid runId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode, ScopeName, JSON_VALUE(Attributes, '$.linkId'), JSON_VALUE(Attributes, '$.linkRevisionId'), JSON_VALUE(Attributes, '$.requestedScopeName') FROM audit.AuditEvents WHERE RunId = @R AND EventType LIKE 'broker.lease.%' ORDER BY Sequence;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<(string, string?, string?, string?, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            string? S(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            rows.Add((reader.GetString(0), S(1), S(2), S(3), S(4), S(5)));
        }

        return rows;
    }

    /// <summary>The core: one published agent, one connection, two projects, each with its own link: each run signs in with its project's own login.</summary>
    [Fact]
    public async Task TwoProjects_EachRunIsIssuedItsOwnLinksLogin_AndTheAuditSaysWhichWasIssued()
    {
        var connection = await NewConnectionAsync();
        var linkA = await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);
        var linkB = await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectB, "HttpApi", ProjectLinkFixture.LoginB);

        var runA = await FreshRunAsync(_f.ProjectA);
        var a = await GrantedAsync(await LeaseAsync(runA, connection));
        var b = await GrantedAsync(await LeaseAsync(_f.RunB, connection));

        Assert.Equal(ProjectLinkFixture.LoginA, a.Scope);
        Assert.Equal(ProjectLinkFixture.Marker(ProjectLinkFixture.LoginA), a.Value);
        Assert.Equal(linkA.LinkId, a.LinkId);
        Assert.Equal(linkA.RevisionId, a.RevisionId);
        Assert.Equal(ProjectLinkFixture.LoginB, b.Scope);
        Assert.Equal(ProjectLinkFixture.Marker(ProjectLinkFixture.LoginB), b.Value);
        Assert.Equal(linkB.LinkId, b.LinkId);

        // SE-P12: the lease record holds the ISSUED pair; the legacy audit row too (its reason names the link); the platform trail holds issued pair, link ids and the requested pair.
        var lease = await BrokerTestData.ReadLeaseAsync(a.LeaseId);
        Assert.Equal(ProjectLinkFixture.LoginA, lease!.ScopeName);
        var legacy = Assert.Single(await BrokerTestData.ReadAuditAsync(runA.RunId), row => row.StartsWith("Allow|", StringComparison.Ordinal));
        Assert.Contains("|" + ProjectLinkFixture.LoginA + "|", legacy);
        Assert.Contains(linkA.LinkId.ToString("N"), legacy);
        var trail = Assert.Single(await TrailAsync(runA.RunId));
        Assert.Equal("broker.lease.granted", trail.Type);
        Assert.Equal(ProjectLinkFixture.LoginA, trail.Scope);
        Assert.Equal(linkA.LinkId.ToString("D"), trail.LinkId);
        Assert.Equal(linkA.RevisionId.ToString("D"), trail.RevisionId);
        Assert.Equal("probe-key", trail.Requested);
    }

    /// <summary>A third project with no link fails PROJECT_NOT_LINKED with a fixed detail: no lease row, the denial audited, nothing about the pair, link or project in the body.</summary>
    [Fact]
    public async Task ProjectWithNoLink_IsDenied_ProjectNotLinked_WithNoLease()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);

        var runC = await FreshRunAsync(_f.ProjectC);
        var text = await DeniedAsync(await LeaseAsync(runC, connection), "PROJECT_NOT_LINKED");

        Assert.DoesNotContain(ProjectLinkFixture.LoginA, text);
        Assert.DoesNotContain(_f.ProjectA.ToString("D"), text);
        Assert.DoesNotContain(_f.ProjectC.ToString("D"), text);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(runC.RunId));
        var trail = Assert.Single(await TrailAsync(runC.RunId));
        Assert.Equal("broker.lease.denied", trail.Type);
        Assert.Equal("ProjectNotLinked", trail.Reason);
    }

    /// <summary>A run outside a project is served only by the NULL-project link, never by "any link" (SE-P13), and a project run never by the NULL-project link.</summary>
    [Fact]
    public async Task UngroupedRun_UsesTheNullProjectLink_AndOnlyThat()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);

        // Only project A is linked: the ungrouped run must not borrow it.
        await DeniedAsync(await LeaseAsync(_f.Base, connection), "PROJECT_NOT_LINKED");

        var ungrouped = await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, null, "HttpApi", ProjectLinkFixture.LoginB);
        var granted = await GrantedAsync(await LeaseAsync(_f.Base, connection));
        Assert.Equal(ProjectLinkFixture.LoginB, granted.Scope);
        Assert.Equal(ungrouped.LinkId, granted.LinkId);

        // And a project without its own link does not borrow the NULL-project link.
        await DeniedAsync(await LeaseAsync(_f.RunC, connection), "PROJECT_NOT_LINKED");
    }

    /// <summary>A carried-over link (the connection's own pair) issues exactly today's pair.</summary>
    [Fact]
    public async Task CarriedOverLink_IssuesExactlyTheRequestedPair()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.LinkActiveConnectionAsync(connection, _f.ProjectA);

        var granted = await GrantedAsync(await LeaseAsync(_f.RunA, connection));

        Assert.Equal("probe-key", granted.Scope);
        Assert.Equal(ProjectLinkFixture.Marker("probe-key"), granted.Value);
    }

    /// <summary>QA-P04, the "no republish" proof: a project that only USED a connection before the feature (an email intake on it, no link row) is refused until migration 0070 runs; after the script runs (the real script file, as the migration tool runs it) the very next lease through the real Broker is issued exactly the connection's own pair, from the carried-over link, and the vault value read is the connection's own login. Running the script again changes nothing.</summary>
    [Fact]
    public async Task AfterMigration0070_ACarriedOverProject_IsIssuedTheConnectionsOwnPair_WithoutRepublishing()
    {
        var connection = await NewConnectionAsync();
        var project = await LinkTestData.SeedProjectAsync(_f.Base.TenantId);
        var run = await FreshRunAsync(project);
        await LinkTestData.SeedIntakeAsync(_f.Base.TenantId, project, connection);
        await DeniedAsync(await LeaseAsync(run, connection), "PROJECT_NOT_LINKED"); // before: no link, the new rule refuses

        await LinkTestData.RunMigrationScriptAsync("0070_");

        var (_, ownTarget, ownScope) = await LinkTestData.ReadActivePairAsync(connection);
        var granted = await GrantedAsync(await LeaseAsync(run, connection, ownScope!, targetType: ownTarget!));
        Assert.Equal(ownScope, granted.Scope); // the issued pair IS the connection's own pair
        Assert.Equal(ProjectLinkFixture.Marker(ownScope!), granted.Value);
        Assert.NotNull(granted.LinkId);
        Assert.Equal("CarriedOver", await ScalarAsync("SELECT Origin FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@L", granted.LinkId!.Value)));
        Assert.Equal(ownScope, await ScalarAsync("SELECT CredentialScopeName FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", granted.RevisionId!.Value)));

        await LinkTestData.RunMigrationScriptAsync("0070_");
        var again = await GrantedAsync(await LeaseAsync(run, connection, ownScope!, targetType: ownTarget!));
        Assert.Equal(granted.LinkId, again.LinkId); // idempotent: the same link, no second one
    }

    private static async Task<string?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync() is { } scalar && scalar is not DBNull ? Convert.ToString(scalar) : null;
    }

    /// <summary>A removed link refuses the very next lease.</summary>
    [Fact]
    public async Task RemovedLink_RefusesTheNextLease()
    {
        var connection = await NewConnectionAsync();
        var link = await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);
        await GrantedAsync(await LeaseAsync(_f.RunA, connection));

        await LinkTestData.RemoveLinkAsync(link.LinkId);

        await DeniedAsync(await LeaseAsync(_f.RunA, connection), "PROJECT_NOT_LINKED");
    }

    /// <summary>A pending change has no effect until it is approved: the Approved revision's login is still issued.</summary>
    [Fact]
    public async Task PendingChange_HasNoEffect_UntilApproved()
    {
        var connection = await NewConnectionAsync();
        var link = await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);
        await LinkTestData.AddPendingRevisionAsync(link, _f.Base.TenantId, "HttpApi", ProjectLinkFixture.LoginB);

        var granted = await GrantedAsync(await LeaseAsync(_f.RunA, connection));

        Assert.Equal(ProjectLinkFixture.LoginA, granted.Scope);
    }

    /// <summary>A link that was never approved (only a Pending first revision) is no link at all.</summary>
    [Fact]
    public async Task PendingOnlyLink_IsNotALink()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA, approved: false);

        await DeniedAsync(await LeaseAsync(_f.RunA, connection), "PROJECT_NOT_LINKED");
    }

    /// <summary>A Selected link refuses a missing, an unlisted and a differently-cased operation key in the Broker and grants a listed one; an All link ignores the key.</summary>
    [Fact]
    public async Task SelectedLink_RefusesUnlistedOperations_InTheBroker()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA, "Selected", new[] { "getInvoice", "listInvoices" });
        var all = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, all, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);

        var run = await FreshRunAsync(_f.ProjectA);
        await DeniedAsync(await LeaseAsync(run, connection), "OPERATION_NOT_ALLOWED");
        await DeniedAsync(await LeaseAsync(run, connection, operationKey: "deleteInvoice"), "OPERATION_NOT_ALLOWED");
        await DeniedAsync(await LeaseAsync(run, connection, operationKey: "GETINVOICE"), "OPERATION_NOT_ALLOWED");
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run.RunId));
        var granted = await GrantedAsync(await LeaseAsync(run, connection, operationKey: "getInvoice"));
        Assert.Equal(ProjectLinkFixture.LoginA, granted.Scope);
        await GrantedAsync(await LeaseAsync(_f.RunA, all));
        await GrantedAsync(await LeaseAsync(_f.RunA, all, operationKey: "anything"));
    }

    /// <summary>An operation key longer than 200 characters, or with a control character, is a 400 before any decision.</summary>
    [Fact]
    public async Task OperationKey_IsValidated()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.LinkActiveConnectionAsync(connection, _f.ProjectA);

        Assert.Equal(HttpStatusCode.BadRequest, (await LeaseAsync(_f.RunA, connection, operationKey: new string('k', 201))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await LeaseAsync(_f.RunA, connection, operationKey: "a\nb")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await LeaseAsync(_f.RunA, connection, operationKey: "")).StatusCode);
    }

    /// <summary>SE-P01: a pair registered to ANOTHER project, named by a forged link row, is LinkLoginInvalid (the 403 never names it); the pair registered to the link's own project passes the decision.</summary>
    [Fact]
    public async Task PairRegisteredToAnotherProject_IsRefused_ByTheBroker()
    {
        var own = new CredentialScope("Relational", "rel-own-" + Guid.NewGuid().ToString("N")[..8]);
        await HostBindingData.EnsureCatalogScopeAsync(own);
        var run = await LinkTestData.SeedProjectRunAsync(_f.Base, _f.ProjectA, own);
        var scopeOfB = "pb" + Guid.NewGuid().ToString("N")[..10];
        var scopeOfA = "pa" + Guid.NewGuid().ToString("N")[..10];
        await LinkTestData.RegisterScopeAsync(_f.Base.TenantId, "Relational", scopeOfB, _f.ProjectB);
        await LinkTestData.RegisterScopeAsync(_f.Base.TenantId, "Relational", scopeOfA, _f.ProjectA);
        var connection = await HostBindingData.ActivateConnectionWithoutLinkAsync(await ProbeTestData.SeedTestAsync(_f.Base.TenantId, revisionStatus: "Active", baseUrl: Destination, scope: own));

        // A link of project A that names B's login (forged straight into SQL, as the brief's DoD says).
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "Relational", scopeOfB, assetProjectId: _f.ProjectA);
        var text = await DeniedAsync(await LeaseAsync(run, connection, own.ScopeName, targetType: "Relational"), "LINK_LOGIN_INVALID");
        Assert.DoesNotContain(scopeOfB, text);

        // The project's own registered login (case b) passes the decision: the lease then fails only because the vault holds no value for it (LOGIN_NOT_IN_VAULT, never a policy 403).
        var other = await HostBindingData.ActivateConnectionWithoutLinkAsync(await ProbeTestData.SeedTestAsync(_f.Base.TenantId, revisionStatus: "Active", baseUrl: Destination, scope: own));
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, other, _f.ProjectA, "Relational", scopeOfA, assetProjectId: _f.ProjectA);
        await PassedPolicyAsync(await LeaseAsync(run, other, own.ScopeName, targetType: "Relational"));
    }

    /// <summary>SE-P01 (c) and (d): an unregistered pair or a tenant login through a SHARED asset is issued; through a PROJECT asset (when the link has no registry row for it) it is refused.</summary>
    [Fact]
    public async Task SharedAsset_AllowsAnUnregisteredPair_ProjectAssetDoesNot()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);
        Assert.Equal(ProjectLinkFixture.LoginA, (await GrantedAsync(await LeaseAsync(_f.RunA, connection))).Scope);

        var viaProjectAsset = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, viaProjectAsset, _f.ProjectB, "HttpApi", ProjectLinkFixture.LoginB, assetProjectId: _f.ProjectB);
        await DeniedAsync(await LeaseAsync(_f.RunB, viaProjectAsset), "LINK_LOGIN_INVALID");
    }

    /// <summary>SE-P02: a connection-less lease for a link-only pair is HostBindingRequired (the pair is Bound by a live link revision), not a plain credential read.</summary>
    [Fact]
    public async Task ConnectionLessLease_ForALinkOnlyPair_IsHostBindingRequired()
    {
        var pair = "lo" + Guid.NewGuid().ToString("N")[..10];
        var declaring = await LinkTestData.SeedProjectRunAsync(_f.Base, null, ProjectLinkFixture.Own, new CredentialScope("HttpApi", pair));
        var connection = await NewConnectionAsync();

        // Before any link names the pair it is Unbound: not denied for binding (it fails later only because the vault has no value for it).
        await PassedPolicyAsync(await LeaseAsync(declaring, null, pair));

        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", pair);
        var after = await LeaseAsync(declaring, null, pair);
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        var trail = (await TrailAsync(declaring.RunId)).Last();
        Assert.Equal("HostBindingRequired", trail.Reason);
    }

    /// <summary>SE-P07: a link whose login is a pair the connection REPLACED stops, even though nothing else about the link changed.</summary>
    [Fact]
    public async Task LoginReplacedOnTheConnection_StopsTheLink()
    {
        var connection = await NewConnectionAsync(new CredentialScope("HttpApi", "login-old"));
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", "login-old");
        var runOld = await LinkTestData.SeedProjectRunAsync(_f.Base, _f.ProjectA, new CredentialScope("HttpApi", "login-old"), new CredentialScope("HttpApi", "login-new"));
        Assert.Equal("login-old", (await GrantedAsync(await LeaseAsync(runOld, connection, "login-old"))).Scope);

        await LinkTestData.ReplaceConnectionLoginAsync(connection, "login-new");

        var text = await DeniedAsync(await LeaseAsync(runOld, connection, "login-new"), "LINK_LOGIN_INVALID");
        Assert.DoesNotContain("login-old", text);
    }

    /// <summary>An email intake CYCLE is issued the login of its project's link; without a link it is denied PROJECT_NOT_LINKED.</summary>
    [Fact]
    public async Task IntakeCycle_UsesItsProjectsLink_AndIsDeniedWithoutOne()
    {
        var withLink = await IntakeLeaseData.SeedCycleAsync(_f.Base.TenantId, linkScopeName: "mailbox-b");
        var response = await ProbeAsync(withLink);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            Assert.Equal("mailbox-b", body.RootElement.GetProperty("scopeName").GetString());
            Assert.Equal(ProjectLinkFixture.Marker("mailbox-b"), body.RootElement.GetProperty("secret").GetProperty("password").GetString());
            Assert.True(body.RootElement.TryGetProperty("linkId", out var link) && link.ValueKind == JsonValueKind.String);
        }

        var own = await IntakeLeaseData.SeedCycleAsync(_f.Base.TenantId);
        using (var body = JsonDocument.Parse(await (await ProbeAsync(own)).Content.ReadAsStringAsync()))
        {
            Assert.Equal(IntakeLeaseData.Scope.ScopeName, body.RootElement.GetProperty("scopeName").GetString());
        }

        var noLink = await IntakeLeaseData.SeedCycleAsync(_f.Base.TenantId, link: false);
        var denied = await ProbeAsync(noLink);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedBody = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        Assert.Equal("PROJECT_NOT_LINKED", deniedBody.RootElement.GetProperty("code").GetString());
        Assert.Empty(await IntakeLeaseData.LeasesAsync(noLink));
    }

    private async Task<HttpResponseMessage> ProbeAsync(Guid cycleId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials/probe") { Content = JsonContent.Create(new { intakeCycleId = cycleId }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(_f.Base.TenantId) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>Connection tests keep the connection's own login: a link naming another pair changes nothing for a probe lease.</summary>
    [Fact]
    public async Task ConnectionTest_StillUsesTheConnectionsOwnLogin()
    {
        var test = await ProbeTestData.SeedTestAsync(_f.Base.TenantId, revisionStatus: "Active", baseUrl: Destination);
        var connection = await HostBindingData.ActivateConnectionWithoutLinkAsync(test);
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials/probe") { Content = JsonContent.Create(new { connectionTestId = test }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(_f.Base.TenantId) { ClientId = "agent-runner" }));
        var response = await _f.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("probe-key", body.RootElement.GetProperty("scopeName").GetString());
        Assert.Equal(ProjectLinkFixture.Marker("probe-key"), body.RootElement.GetProperty("secret").GetProperty("apiKey").GetString());
    }

    /// <summary>The REAL run reader returns the run's project (null for a workflow outside a project) with the tenant join.</summary>
    [Fact]
    public async Task RealRunReader_ReadsTheRunsProject()
    {
        var options = new DbContextOptionsBuilder<CredentialBrokerDbContext>().UseSqlServer(TestDatabase.ConnectionString()).Options;
        await using var db = new CredentialBrokerDbContext(options);
        var reader = new EfRunHistoryReader(db);

        var inProject = await reader.GetRunSnapshotAsync(new RunId(_f.RunA.RunId));
        var outside = await reader.GetRunSnapshotAsync(new RunId(_f.Base.RunId));

        Assert.Equal(_f.ProjectA, inProject!.ProjectId);
        Assert.Null(outside!.ProjectId);
    }

    /// <summary>The REAL link reader: fresh reads of the live link, its Approved revision (never a Pending or removed one), the NULL-project key and the operation keys.</summary>
    [Fact]
    public async Task RealLinkReader_ReadsFreshFacts()
    {
        var options = new DbContextOptionsBuilder<CredentialBrokerDbContext>().UseSqlServer(TestDatabase.ConnectionString()).Options;
        await using var db = new CredentialBrokerDbContext(options);
        var reader = new EfProjectConnectionLinkReader(db);
        var connection = await NewConnectionAsync();
        var tenant = _f.Base.TenantId;

        Assert.Null(await reader.FindApprovedAsync(tenant, connection, _f.ProjectA));
        var link = await LinkTestData.SeedLinkAsync(tenant, connection, _f.ProjectA, "HttpApi", ProjectLinkFixture.LoginA, "Selected", new[] { "k1", "k2" });
        var facts = await reader.FindApprovedAsync(tenant, connection, _f.ProjectA);
        Assert.NotNull(facts);
        Assert.Equal(link.LinkId, facts!.LinkId);
        Assert.Equal(link.RevisionId, facts.RevisionId);
        Assert.Equal("Selected", facts.DataScope);
        Assert.Equal(new[] { "k1", "k2" }, facts.OperationKeys.OrderBy(k => k).ToArray());
        Assert.True(facts.AssetExists);
        Assert.Null(facts.AssetProjectId);
        Assert.Null(await reader.FindApprovedAsync(tenant, connection, null));
        Assert.Null(await reader.FindApprovedAsync(tenant, connection, _f.ProjectB));
        Assert.Null(await reader.FindApprovedAsync(Guid.NewGuid(), connection, _f.ProjectA));

        await LinkTestData.RemoveLinkAsync(link.LinkId);
        Assert.Null(await reader.FindApprovedAsync(tenant, connection, _f.ProjectA));

        var pair = "rf" + Guid.NewGuid().ToString("N")[..10];
        await LinkTestData.RegisterScopeAsync(tenant, "Relational", pair, _f.ProjectB);
        var registered = await reader.ReadPairFactsAsync(tenant, connection, "Relational", pair.ToUpperInvariant());
        Assert.True(registered.Registered);
        Assert.Equal(_f.ProjectB, registered.RegisteredProjectId);
        Assert.False((await reader.ReadPairFactsAsync(tenant, connection, "HttpApi", "never-registered")).Registered);
    }
}
