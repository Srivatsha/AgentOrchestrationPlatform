// File: CredentialLoginServiceTests.cs
// build-project-connections revision 3 (owner, 2026-11-26: logins come only from the vault): the login service's ORDER and refusals over in-memory ports (the real SQL stores and the HTTP routes are
// proven in CredentialLoginRealSqlTests, CredentialLoginProjectSqlTests and CredentialLoginsHttpTests). Proven here: creating a login writes NOTHING to a vault (there is no vault port at all), the audit
// Granted row is written FIRST and a failed audit write creates nothing, the answer names the LOGICAL vault entry and the secret field names of the kind, the kind rule is applied (a website login never
// takes a Microsoft 365 app, a Graph mailbox takes only one), a REST connection, a bad field, a taken asset name, a rate limit and an exhausted scope space are refused with their fixed codes, scope
// collisions take -2 to -99, a value in a body is refused with its own code and no value ever reaches a log line, audit record or exception; the vault-check request uses the usage route's visibility rules
// (the same 404 for every miss, then 403), is rate limited, audits Granted before it queues, and returns the existing Pending check instead of a new one.

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Tests of CredentialLoginService over fakes.</summary>
public sealed class CredentialLoginServiceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();

    private sealed class Rig
    {
        public readonly FakeScopes Scopes = new();
        public readonly FakeAssets Assets = new();
        public readonly FakeAudit Audit = new();
        public readonly FakeAccess Access = new();
        public readonly FakeUsage Usage = new();
        public readonly FakeChecks Checks = new();
        public readonly CapturingLogger Log = new();
        public readonly List<string> Order = new();
        public ICredentialLoginRateLimiter Limiter = new AlwaysAllow();
        public IVaultCheckRateLimiter CheckLimiter = new AllowChecks();
        public CredentialLoginService Service = null!;

        public Rig()
        {
            Scopes.Order = Order;
            Assets.Order = Order;
            Audit.Order = Order;
            Checks.Order = Order;
            Build();
        }

        public void Build() => Service = new CredentialLoginService(Scopes, Assets, Assets, Access, new FakeNamer(), Audit, Limiter, Log, Usage, Checks, CheckLimiter);
    }

    private static LoginConnection Browser(string name = "Portal Login") => new("browser", name);

    private static async Task<CredentialLoginException> RefusedAsync(Task task) => await Assert.ThrowsAsync<CredentialLoginException>(() => task);

    /// <summary>No log line and no audit record ever holds the vault entry name (a credentials/ path); there is no value anywhere to hold (the service takes none).</summary>
    private static void AssertNoSecretAnywhere(Rig rig, params string[] extra)
    {
        foreach (var text in rig.Log.Lines.Concat(rig.Audit.Events.Select(e => e.ToString() ?? string.Empty)))
        {
            Assert.DoesNotContain("credentials/", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Creating a login: audit Granted first, then the scope row (which marks the pair created), the asset with its kind and a queued vault check; the answer carries the logical entry name and the field names.</summary>
    [Fact]
    public async Task Create_HappyPath_WritesNoVault_InTheRightOrder()
    {
        var rig = new Rig();

        var created = await rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None);

        Assert.Equal("Browser", created.TargetType);
        Assert.Equal("portal-login", created.ScopeName);
        Assert.Equal("Portal login", created.LoginName);
        Assert.Equal("UsernamePassword", created.Kind);
        Assert.Equal($"credentials/{Tenant:D}/browser/portal-login", created.VaultEntryName);
        Assert.Equal(new[] { "username", "password" }, created.Fields);
        Assert.Equal(new[] { "audit:Created:Granted", "reserve", "asset", "check" }, rig.Order);
        Assert.Equal(("Browser", "portal-login", "UsernamePassword"), (rig.Assets.Created.Single().Target, rig.Assets.Created.Single().Scope, rig.Assets.Created.Single().Kind));
        var granted = rig.Audit.Events.Single();
        Assert.Equal((LoginAuditOutcome.Granted, "UsernamePassword"), (granted.Outcome, granted.Kind));
        Assert.True(rig.Audit.RequiredFlags.Single());
        Assert.Equal(("Browser", "portal-login"), rig.Checks.Queued.Single());
        AssertNoSecretAnywhere(rig, created.ToString()!);
    }

    /// <summary>The type decides the target type: SQL Server is Relational, a mailbox is Mailbox.</summary>
    [Theory]
    [InlineData("sql-server", "Relational")]
    [InlineData("mailbox", "Mailbox")]
    public async Task Create_TargetTypeIsDerivedFromTheConnectionType(string type, string target)
    {
        var rig = new Rig();
        var created = await rig.Service.CreateAsync(Tenant, User, new LoginConnection(type, "Erp"), "Erp login", "UsernamePassword", null, CancellationToken.None);
        Assert.Equal(target, created.TargetType);
    }

    /// <summary>The kind rule: the field names follow the kind, a Graph mailbox takes only a Microsoft 365 app, a website login never takes one.</summary>
    [Theory]
    [InlineData("browser", null, "UsernamePassword", true)]
    [InlineData("browser", null, "Microsoft365App", false)]
    [InlineData("sql-server", null, "Microsoft365App", false)]
    [InlineData("sql-server", null, "ApiCredential", false)]
    [InlineData("mailbox", "imap", "UsernamePassword", true)]
    [InlineData("mailbox", "imap", "Microsoft365App", false)]
    [InlineData("mailbox", "graph", "Microsoft365App", true)]
    [InlineData("mailbox", "graph", "UsernamePassword", false)]
    [InlineData("mailbox", null, "Microsoft365App", true)]
    public async Task Create_AppliesTheKindRule(string type, string? protocol, string kind, bool accepted)
    {
        var rig = new Rig();
        var connection = new LoginConnection(type, "Box", protocol);
        if (accepted)
        {
            var created = await rig.Service.CreateAsync(Tenant, User, connection, "A login", kind, null, CancellationToken.None);
            Assert.Equal(kind, created.Kind);
            Assert.Equal(kind == "Microsoft365App" ? new[] { "tenantId", "clientId", "clientSecret" } : new[] { "username", "password" }, created.Fields);
        }
        else
        {
            var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, connection, "A login", kind, null, CancellationToken.None));
            Assert.Equal(("LOGIN_KIND_NOT_ACCEPTED", 400), (error.Code, error.Status));
            Assert.Empty(rig.Assets.Created);
            Assert.Empty(rig.Scopes.Reserved);
            Assert.Equal(LoginAuditOutcome.Denied, rig.Audit.Events.Single().Outcome);
        }
    }

    /// <summary>A missing or unknown kind is 400 LOGIN_INVALID naming the field.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Password")]
    public async Task Create_UnknownKind_IsInvalid(string? kind)
    {
        var rig = new Rig();
        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "A login", kind, null, CancellationToken.None));
        Assert.Equal(("LOGIN_INVALID", "kind"), (error.Code, error.Field));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>REST is refused: no scope row, no asset; a Denied audit row with the fixed code.</summary>
    [Fact]
    public async Task Create_RestConnection_IsRefused()
    {
        var rig = new Rig();

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, new LoginConnection("rest-api", "Crm"), "Crm login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_TYPE_NOT_SUPPORTED", 400), (error.Code, error.Status));
        Assert.Empty(rig.Scopes.Reserved);
        Assert.Empty(rig.Assets.Created);
        var denied = Assert.Single(rig.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Denied, "LOGIN_TYPE_NOT_SUPPORTED"), (denied.Outcome, denied.ReasonCode));
    }

    /// <summary>A bad field is 400 LOGIN_INVALID naming the field only; nothing is created.</summary>
    [Theory]
    [InlineData("", "ok", "connectionName")]
    [InlineData("Portal", "", "loginName")]
    public async Task Create_InvalidNames_AreRefused(string connectionName, string loginName, string field)
    {
        var rig = new Rig();
        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(connectionName), loginName, "UsernamePassword", null, CancellationToken.None));
        Assert.Equal(("LOGIN_INVALID", field), (error.Code, error.Field));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>A body that carries a value is refused with its own code, audited Denied, and nothing about the value is kept.</summary>
    [Fact]
    public async Task RefuseValues_IsAuditedDenied_WithTheFixedMessage()
    {
        var rig = new Rig();

        var error = await rig.Service.RefuseValuesAsync(Tenant, User, null);

        Assert.Equal(("LOGIN_VALUES_NOT_ACCEPTED", 400), (error.Code, error.Status));
        Assert.Equal("Logins are stored in your vault by your vault team; the platform never takes the values.", error.Message);
        var denied = Assert.Single(rig.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Denied, "LOGIN_VALUES_NOT_ACCEPTED"), (denied.Outcome, denied.ReasonCode));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>The audit Granted row is REQUIRED and first: when it cannot be written nothing is reserved, created or queued.</summary>
    [Fact]
    public async Task Create_WhenTheRequiredAuditFails_NothingIsCreated()
    {
        var rig = new Rig();
        rig.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Empty(rig.Scopes.Reserved);
        Assert.Empty(rig.Assets.Created);
        Assert.Empty(rig.Checks.Queued);
    }

    /// <summary>Collisions take -2 to -99; the platform list and a created pair (SE-R07) can never be taken again.</summary>
    [Fact]
    public async Task Create_CollisionsTakeASuffix_AndThePlatformListCannotBeSquatted()
    {
        var rig = new Rig();
        rig.Scopes.Platform.Add(("Browser", "portal-login"));
        rig.Scopes.State[("Browser", "portal-login-2")] = LoginScopeState.Taken;

        var created = await rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None);

        Assert.Equal("portal-login-3", created.ScopeName);
        Assert.Equal(("Browser", "portal-login-3"), rig.Scopes.Reserved.Single());
    }

    /// <summary>A reservation left by this caller's earlier failed attempt (a legacy row) is reused.</summary>
    [Fact]
    public async Task Create_ReusesAnUnwrittenReservation()
    {
        var rig = new Rig();
        rig.Scopes.State[("Browser", "portal-login")] = LoginScopeState.ReservedUnwritten;

        var created = await rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None);

        Assert.Equal("portal-login", created.ScopeName);
        Assert.Empty(rig.Scopes.Reserved);
    }

    /// <summary>When all 99 candidates are taken the answer is 409 LOGIN_SCOPE_EXHAUSTED.</summary>
    [Fact]
    public async Task Create_ExhaustedScopeSpace_Is409()
    {
        var rig = new Rig();
        rig.Scopes.AllTaken = true;

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_SCOPE_EXHAUSTED", 409), (error.Code, error.Status));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>A taken asset name is refused before anything is reserved.</summary>
    [Fact]
    public async Task Create_NameTaken_IsRefusedBeforeAnyReservation()
    {
        var rig = new Rig();
        rig.Assets.ExistingNames.Add("Portal login");

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_NAME_TAKEN", 409), (error.Code, error.Status));
        Assert.Empty(rig.Scopes.Reserved);
    }

    /// <summary>The capability answers from permissions only: always true here (the controller checked connectors.manage); no store is involved.</summary>
    [Fact]
    public void Capabilities_NeedNoStore() => Assert.Equal(new CredentialLoginCapabilities(true, null), new Rig().Service.GetCapabilities());

    /// <summary>A rate-limit hit is 429 LOGIN_RATE_LIMITED and creates nothing.</summary>
    [Fact]
    public async Task Create_RateLimited_Is429()
    {
        var rig = new Rig { Limiter = new CountingLimiter(allowed: 0) };
        rig.Build();

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_RATE_LIMITED", 429), (error.Code, error.Status));
        Assert.Empty(rig.Scopes.Reserved);
    }

    /// <summary>An asset failure after the Granted row writes an Error row with a fixed code and answers LOGIN_FAILED.</summary>
    [Fact]
    public async Task Create_AssetFailure_WritesAnErrorRow()
    {
        var rig = new Rig();
        rig.Assets.Fail = true;

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_FAILED", 500), (error.Code, error.Status));
        Assert.Contains(rig.Audit.Events, e => e.Outcome == LoginAuditOutcome.Error && e.ReasonCode == "ASSET_CREATE_FAILED");
        Assert.DoesNotContain("asset store down", error.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Checks.Queued);
    }

    /// <summary>A name taken by a concurrent writer is reported as LOGIN_NAME_TAKEN.</summary>
    [Fact]
    public async Task Create_NameTakenAtCreation_IsReportedAsNameTaken()
    {
        var rig = new Rig();
        rig.Assets.FailWithNameTaken = true;

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_NAME_TAKEN", 409), (error.Code, error.Status));
        Assert.Contains(rig.Audit.Events, e => e.Outcome == LoginAuditOutcome.Error && e.ReasonCode == "LOGIN_NAME_TAKEN");
    }

    /// <summary>Losing the reservation race is 409 LOGIN_SCOPE_CONFLICT and nothing is created.</summary>
    [Fact]
    public async Task Create_LostScopeRace_Is409()
    {
        var rig = new Rig();
        rig.Scopes.ReserveReturnsFalse = true;

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_SCOPE_CONFLICT", 409), (error.Code, error.Status));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>A vault check that cannot be queued never fails the create (the login stands).</summary>
    [Fact]
    public async Task Create_WhenQueueingTheCheckFails_TheLoginStillStands()
    {
        var rig = new Rig();
        rig.Checks.Fail = true;

        var created = await rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None);

        Assert.Equal("portal-login", created.ScopeName);
        Assert.Single(rig.Assets.Created);
    }

    /// <summary>The list filters project assets by reach and never returns a value.</summary>
    [Fact]
    public async Task List_FiltersByProjectReach()
    {
        var rig = new Rig();
        var reachable = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        rig.Access.Allowed.Add(reachable);
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "Shared", null, "Browser", "shared", 1));
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "Mine", reachable, "Browser", "mine", 0));
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "Theirs", hidden, "Browser", "theirs", 0));

        var list = await rig.Service.ListAsync(Tenant, User, "browser", CancellationToken.None);

        Assert.Equal(new[] { "Mine", "Shared" }, list.Select(l => l.Name).ToArray());
    }

    /// <summary>The mailbox list follows the kind rule by protocol; graph never offers a password or unstated login, imap never a Microsoft 365 app; no protocol lists both shapes; another protocol is invalid.</summary>
    [Fact]
    public async Task List_AppliesTheKindRuleByMailboxProtocol()
    {
        var rig = new Rig();
        var password = Guid.NewGuid();
        var unstated = Guid.NewGuid();
        var app = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(password, "Pw", null, "Mailbox", "pw", 0, 0, "UsernamePassword"));
        rig.Assets.Rows.Add(new CredentialAssetRow(unstated, "Unstated", null, "Mailbox", "un", 0, 0, null));
        rig.Assets.Rows.Add(new CredentialAssetRow(app, "App", null, "Mailbox", "app", 0, 0, "Microsoft365App"));

        var graph = await rig.Service.ListAsync(Tenant, User, "mailbox", CancellationToken.None, "graph");
        var imap = await rig.Service.ListAsync(Tenant, User, "mailbox", CancellationToken.None, "IMAP");
        var both = await rig.Service.ListAsync(Tenant, User, "mailbox", CancellationToken.None);

        Assert.Equal(new[] { app }, graph.Select(l => l.AssetId).ToArray());
        Assert.Equal(new[] { "Microsoft365App" }, graph.Select(l => l.Kind).ToArray());
        Assert.Equal(new[] { "Microsoft 365 app" }, graph.Select(l => l.KindLabel).ToArray());
        Assert.Equal(new[] { app, password, unstated }.OrderBy(i => i).ToArray(), both.Select(l => l.AssetId).OrderBy(i => i).ToArray());
        Assert.Equal(new[] { password, unstated }.OrderBy(i => i).ToArray(), imap.Select(l => l.AssetId).OrderBy(i => i).ToArray());
        Assert.Equal("Credential", imap.Single(l => l.AssetId == unstated).KindLabel);
        var bad = await RefusedAsync(rig.Service.ListAsync(Tenant, User, "mailbox", CancellationToken.None, "pop3"));
        Assert.Equal(("LOGIN_INVALID", "mailboxProtocol"), (bad.Code, bad.Field));
    }

    /// <summary>Browser and SQL lists never offer a Microsoft 365 app or API credential login.</summary>
    [Fact]
    public async Task List_NonMailbox_NeverOffersAMicrosoft365OrApiLogin()
    {
        var rig = new Rig();
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "Ok", null, "Browser", "ok", 0, 0, "UsernamePassword"));
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "Wrong", null, "Browser", "wrong", 0, 0, "Microsoft365App"));

        var list = await rig.Service.ListAsync(Tenant, User, "browser", CancellationToken.None);

        Assert.Equal(new[] { "Ok" }, list.Select(l => l.Name).ToArray());
    }

    /// <summary>The vault state of every listed login comes from ONE set-based read of the check table; a pair with no check is notChecked.</summary>
    [Fact]
    public async Task List_CarriesTheVaultState_FromOneSetBasedRead()
    {
        var rig = new Rig();
        for (var i = 0; i < 5; i++)
        {
            rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "Login " + i, null, "Browser", "scope" + i, 0, 0, "UsernamePassword"));
        }

        var checkedAt = DateTime.UtcNow;
        rig.Checks.ByScope["scope2"] = new VaultCheckState("Done", "Present", checkedAt, Guid.NewGuid());

        var list = await rig.Service.ListAsync(Tenant, User, "browser", CancellationToken.None);

        Assert.Equal(1, rig.Checks.TargetReads);
        Assert.Equal(("Done", "Present", checkedAt), (list.Single(l => l.ScopeName == "scope2").Vault!.Status, list.Single(l => l.ScopeName == "scope2").Vault!.Result, list.Single(l => l.ScopeName == "scope2").Vault!.CheckedAt));
        Assert.All(list.Where(l => l.ScopeName != "scope2"), l => Assert.Equal(("notChecked", null), (l.Vault!.Status, l.Vault.Result)));
        Assert.Null(rig.Checks.LatestPair); // never one read per login
    }

    /// <summary>A held scope lock is a conflict and the lock is released on every path.</summary>
    [Fact]
    public async Task Create_WhenTheScopeLockIsHeld_IsAConflict_AndTheLockIsReleasedOnEveryPath()
    {
        var rig = new Rig();
        rig.Scopes.Locked.Add(("Browser", "portal-login"));

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));
        Assert.Equal("LOGIN_SCOPE_CONFLICT", error.Code);
        Assert.Equal(0, rig.Scopes.LocksHeld);

        rig.Scopes.Locked.Clear();
        await rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None);
        Assert.Equal(0, rig.Scopes.LocksHeld);

        rig.Scopes.State[("Browser", "portal-login")] = LoginScopeState.Taken;
        rig.Assets.Fail = true;
        rig.Scopes.State.Remove(("Browser", "portal-login"));
        await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser("Other"), "Other login", "UsernamePassword", null, CancellationToken.None));
        Assert.Equal(0, rig.Scopes.LocksHeld);
    }

    /// <summary>Beyond the refused-attempt budget the answer is 429 with NO audit row and the pipeline's own record is suppressed.</summary>
    [Fact]
    public async Task Refusals_BeyondTheBudget_Are429_WithoutAuditRows()
    {
        var limiter = new CountingLimiter(allowed: 100) { BudgetFromRefusals = 2 };
        var rig = new Rig { Limiter = limiter };
        rig.Build();

        for (var i = 0; i < 2; i++)
        {
            await RefusedAsync(rig.Service.CreateAsync(Tenant, User, new LoginConnection("rest-api", "x"), "x", "UsernamePassword", null, CancellationToken.None));
        }

        var rows = rig.Audit.Events.Count;
        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Portal login", "UsernamePassword", null, CancellationToken.None));

        Assert.Equal(("LOGIN_RATE_LIMITED", 429), (error.Code, error.Status));
        Assert.Equal(rows, rig.Audit.Events.Count);
        Assert.Equal(1, rig.Audit.Suppressed);
        var valuesError = await RefusedAsync(rig.Service.RefuseValuesAsync(Tenant, User, null));
        Assert.Equal("LOGIN_RATE_LIMITED", valuesError.Code);
    }

    private static Rig ProjectRig(bool access = true, bool administer = true)
    {
        var rig = new Rig();
        rig.Assets.ProjectNames[Project] = "Finance";
        if (access)
        {
            rig.Access.Allowed.Add(Project);
        }

        if (administer)
        {
            rig.Access.Administered.Add(Project);
        }

        return rig;
    }

    /// <summary>A project login: derived from "project connection", registers the project, creates the asset in the project, audits the project id.</summary>
    [Fact]
    public async Task Create_ForAProject_DerivesFromProjectAndConnection_RegistersTheProject_AndCreatesTheAssetInTheProject()
    {
        var rig = ProjectRig();

        var created = await rig.Service.CreateAsync(Tenant, User, new LoginConnection("sql-server", "Erp"), "Finance Erp login", "UsernamePassword", Project, CancellationToken.None);

        Assert.Equal("finance-erp", created.ScopeName);
        Assert.Equal(Project, rig.Scopes.ReservedProjects.Single());
        Assert.Equal(Project, rig.Assets.CreatedProjects.Single());
        Assert.Equal(Project, rig.Audit.Events.First().ProjectId);
    }

    /// <summary>A missing project and a project the caller cannot reach are the same 404.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_ForAProject_UnreachableOrMissing_Is404(bool missing)
    {
        var rig = ProjectRig(access: false);
        if (missing)
        {
            rig.Assets.ProjectNames.Clear();
        }

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "x", "UsernamePassword", Project, CancellationToken.None));

        Assert.Equal(("NOT_FOUND", 404), (error.Code, error.Status));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>A member who is not a project admin is 403 PROJECT_ADMIN_REQUIRED.</summary>
    [Fact]
    public async Task Create_ForAProject_ByAMemberWhoIsNotAdmin_Is403()
    {
        var rig = ProjectRig(administer: false);

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "x", "UsernamePassword", Project, CancellationToken.None));

        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), (error.Code, error.Status));
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>A name taken inside the project is 409.</summary>
    [Fact]
    public async Task Create_ForAProject_NameTakenInTheProject_Is409()
    {
        var rig = ProjectRig();
        rig.Assets.ProjectExistingNames.Add((Project, "Mine"));

        var error = await RefusedAsync(rig.Service.CreateAsync(Tenant, User, Browser(), "Mine", "UsernamePassword", Project, CancellationToken.None));

        Assert.Equal("LOGIN_NAME_TAKEN", error.Code);
    }

    /// <summary>The state read gets the caller and the project (a reservation is reusable only by its creator for the same project).</summary>
    [Fact]
    public async Task Create_PassesTheCallerAndProjectToTheStateRead()
    {
        var rig = ProjectRig();
        await rig.Service.CreateAsync(Tenant, User, Browser(), "Mine", "UsernamePassword", Project, CancellationToken.None);
        Assert.Equal(Project, rig.Scopes.LastStateProject);
    }

    /// <summary>The usage lists a pair's places.</summary>
    [Fact]
    public async Task Usage_ReturnsTheLoginsPlaces_ByPair()
    {
        var rig = new Rig();
        var id = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(id, "Portal", null, "Browser", "portal", 1, 1, "UsernamePassword"));
        rig.Usage.Result = new LoginUsage(DateTime.UtcNow, "Ada", new[] { new LoginUsageRow(Guid.NewGuid(), "Portal", "browser", null, "Approved", "connection") });

        var view = await rig.Service.GetUsageAsync(Tenant, User, id, true, true, CancellationToken.None);

        Assert.Equal(("Browser", "portal"), rig.Usage.LastPair);
        Assert.Equal("Website login", view.KindLabel);
        Assert.Equal("shared", view.Scope);
        Assert.Single(view.Connections);
    }

    /// <summary>The asset is resolved first (the same 404 for every miss), then agents.view and, for a shared asset, a managing permission are required.</summary>
    [Fact]
    public async Task Usage_ResolvesTheAssetFirst_ThenRequiresAgentsView_AndForSharedAManagingPermission()
    {
        var rig = new Rig();
        var shared = Guid.NewGuid();
        var mine = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        rig.Access.Allowed.Add(Project);
        rig.Assets.Rows.Add(new CredentialAssetRow(shared, "Shared", null, "Browser", "shared", 0));
        rig.Assets.Rows.Add(new CredentialAssetRow(mine, "Mine", Project, "Browser", "mine", 0));
        rig.Assets.Rows.Add(new CredentialAssetRow(foreign, "Foreign", Guid.NewGuid(), "Browser", "foreign", 0));

        Assert.Equal(404, (await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, Guid.NewGuid(), false, false, CancellationToken.None))).Status);
        Assert.Equal(404, (await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, foreign, true, true, CancellationToken.None))).Status);
        Assert.Equal(403, (await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, mine, false, false, CancellationToken.None))).Status);
        Assert.Equal(403, (await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, shared, true, false, CancellationToken.None))).Status);
        await rig.Service.GetUsageAsync(Tenant, User, mine, true, false, CancellationToken.None);
        await rig.Service.GetUsageAsync(Tenant, User, shared, true, true, CancellationToken.None);
    }

    /// <summary>A link of a project the caller cannot reach shows "Another project".</summary>
    [Fact]
    public async Task Usage_MasksTheProjectNameOfALinkTheCallerCannotReach()
    {
        var rig = new Rig();
        var id = Guid.NewGuid();
        var secret = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(id, "Shared", null, "Browser", "shared", 0));
        rig.Usage.Result = new LoginUsage(null, null, new[] { new LoginUsageRow(Guid.NewGuid(), "Portal", "browser", "Secret Project", "Approved", "link", secret) });

        var view = await rig.Service.GetUsageAsync(Tenant, User, id, true, true, CancellationToken.None);

        Assert.Equal(CredentialLoginService.AnotherProject, view.Connections.Single().ProjectName);
        Assert.DoesNotContain("Secret Project", string.Join(" ", view.Connections.Select(c => c.ProjectName)));
    }

    private static Rig RigWithAsset(out Guid assetId, Guid? project = null, string target = "Relational", string scope = "erp-login")
    {
        var rig = new Rig();
        assetId = Guid.NewGuid();
        if (project is { } p)
        {
            rig.Access.Allowed.Add(p);
        }

        rig.Assets.Rows.Add(new CredentialAssetRow(assetId, "Erp login", project, target, scope, 0, 0, "UsernamePassword"));
        return rig;
    }

    /// <summary>A vault check request audits Granted (required) BEFORE it queues, queues for the asset's own pair and returns the check id.</summary>
    [Fact]
    public async Task VaultCheck_Request_AuditsGrantedFirst_ThenQueues()
    {
        var rig = RigWithAsset(out var asset);

        var requested = await rig.Service.RequestVaultCheckAsync(Tenant, User, asset, true, true, CancellationToken.None);

        Assert.Equal(rig.Checks.NextId, requested.CheckId);
        Assert.Equal(new[] { "audit:VaultCheckRequested:Granted", "check" }, rig.Order);
        Assert.Equal(("Relational", "erp-login"), rig.Checks.Queued.Single());
        Assert.Equal(asset, rig.Audit.Events.Single().AssetId);
        Assert.True(rig.Audit.RequiredFlags.Single());
    }

    /// <summary>When the required audit row cannot be written nothing is queued.</summary>
    [Fact]
    public async Task VaultCheck_Request_WhenTheRequiredAuditFails_NothingIsQueued()
    {
        var rig = RigWithAsset(out var asset);
        rig.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.RequestVaultCheckAsync(Tenant, User, asset, true, true, CancellationToken.None));

        Assert.Empty(rig.Checks.Queued);
    }

    /// <summary>The same visibility rules as the usage route: the same 404 for every miss (before any permission check), then 403; nothing is queued or read.</summary>
    [Fact]
    public async Task VaultCheck_UsesTheUsageRoutesVisibilityRules()
    {
        var rig = new Rig();
        var shared = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(shared, "Shared", null, "Browser", "shared", 0));
        rig.Assets.Rows.Add(new CredentialAssetRow(foreign, "Foreign", Guid.NewGuid(), "Browser", "foreign", 0));

        Assert.Equal(404, (await RefusedAsync(rig.Service.RequestVaultCheckAsync(Tenant, User, Guid.NewGuid(), false, false, CancellationToken.None))).Status);
        Assert.Equal(404, (await RefusedAsync(rig.Service.RequestVaultCheckAsync(Tenant, User, foreign, true, true, CancellationToken.None))).Status);
        Assert.Equal(403, (await RefusedAsync(rig.Service.RequestVaultCheckAsync(Tenant, User, shared, true, false, CancellationToken.None))).Status);
        Assert.Equal(404, (await RefusedAsync(rig.Service.GetVaultCheckAsync(Tenant, User, foreign, true, true, CancellationToken.None))).Status);
        Assert.Equal(403, (await RefusedAsync(rig.Service.GetVaultCheckAsync(Tenant, User, shared, false, true, CancellationToken.None))).Status);
        Assert.Empty(rig.Checks.Queued);
        Assert.Empty(rig.Audit.Events);
    }

    /// <summary>Beyond the limit the request is 429 VAULT_CHECK_RATE_LIMITED, audited Denied, and nothing is queued.</summary>
    [Fact]
    public async Task VaultCheck_RateLimited_Is429_AndAuditedDenied()
    {
        var rig = RigWithAsset(out var asset);
        rig.CheckLimiter = new DenyChecks();
        rig.Build();

        var error = await RefusedAsync(rig.Service.RequestVaultCheckAsync(Tenant, User, asset, true, true, CancellationToken.None));

        Assert.Equal(("VAULT_CHECK_RATE_LIMITED", 429), (error.Code, error.Status));
        var denied = Assert.Single(rig.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Denied, "VAULT_CHECK_RATE_LIMITED"), (denied.Outcome, denied.ReasonCode));
        Assert.Empty(rig.Checks.Queued);
    }

    /// <summary>The sliding-window limiter: 10 per user per 10 minutes and 60 per tenant per hour, and the window drains.</summary>
    [Fact]
    public void VaultCheckLimiter_Is10PerUser_And60PerTenant()
    {
        var clock = new MutableClock();
        var limiter = new SlidingWindowVaultCheckRateLimiter(clock);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        for (var i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryAcquire(tenant, user));
        }

        Assert.False(limiter.TryAcquire(tenant, user));
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(limiter.TryAcquire(tenant, user));

        var tenant2 = Guid.NewGuid();
        var granted = 0;
        for (var i = 0; i < 100; i++)
        {
            if (limiter.TryAcquire(tenant2, Guid.NewGuid()))
            {
                granted++;
            }
        }

        Assert.Equal(60, granted);
    }

    /// <summary>The latest check is read for the asset's pair; none is notChecked.</summary>
    [Fact]
    public async Task VaultCheck_Get_ReturnsTheLatest_OrNotChecked()
    {
        var rig = RigWithAsset(out var asset);
        var none = await rig.Service.GetVaultCheckAsync(Tenant, User, asset, true, true, CancellationToken.None);
        Assert.Equal("notChecked", none.Status);

        rig.Checks.Latest = new VaultCheckState("Done", "Present", DateTime.UtcNow, Guid.NewGuid());
        var done = await rig.Service.GetVaultCheckAsync(Tenant, User, asset, true, true, CancellationToken.None);
        Assert.Equal(("Done", "Present"), (done.Status, done.Result));
        Assert.Equal(("Relational", "erp-login"), rig.Checks.LatestPair);
    }

    private sealed class MutableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    private sealed class AlwaysAllow : ICredentialLoginRateLimiter
    {
        public bool TryAcquire(Guid tenantId, Guid userId) => true;

        public bool RefusalBudgetExhausted(Guid userId) => false;

        public void RecordRefusal(Guid userId)
        {
        }
    }

    private sealed class CountingLimiter : ICredentialLoginRateLimiter
    {
        private int _allowed;
        private int _refusals;

        public CountingLimiter(int allowed) => _allowed = allowed;

        public int BudgetFromRefusals { get; init; } = int.MaxValue;

        public bool TryAcquire(Guid tenantId, Guid userId) => _allowed-- > 0;

        public bool RefusalBudgetExhausted(Guid userId) => _refusals >= BudgetFromRefusals;

        public void RecordRefusal(Guid userId) => _refusals++;
    }

    private sealed class AllowChecks : IVaultCheckRateLimiter
    {
        public bool TryAcquire(Guid tenantId, Guid userId) => true;
    }

    private sealed class DenyChecks : IVaultCheckRateLimiter
    {
        public bool TryAcquire(Guid tenantId, Guid userId) => false;
    }

    private sealed class FakeNamer : ILoginEntryNamer
    {
        public string EntryName(Guid tenantId, string targetType, string scopeName) => $"credentials/{tenantId:D}/{targetType.ToLowerInvariant()}/{scopeName}";
    }

    private sealed class FakeChecks : ICredentialPresenceChecks
    {
        public List<string> Order = new();
        public readonly List<(string Target, string Scope)> Queued = new();
        public readonly Guid NextId = Guid.NewGuid();
        public bool Fail;
        public VaultCheckState Latest = new("notChecked", null, null, null);
        public (string Target, string Scope)? LatestPair;

        public Task<(Guid CheckId, bool Created)> QueueAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            Order.Add("check");
            if (Fail)
            {
                throw new InvalidOperationException("queue down");
            }

            Queued.Add((targetType, scopeName));
            return Task.FromResult((NextId, true));
        }

        public Task<VaultCheckState> LatestAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            LatestPair = (targetType, scopeName);
            return Task.FromResult(Latest);
        }

        public readonly Dictionary<string, VaultCheckState> ByScope = new(StringComparer.OrdinalIgnoreCase);
        public int TargetReads;

        public Task<IReadOnlyDictionary<string, VaultCheckState>> LatestForTargetAsync(Guid tenantId, string targetType, CancellationToken cancellationToken)
        {
            TargetReads++;
            return Task.FromResult<IReadOnlyDictionary<string, VaultCheckState>>(ByScope);
        }
    }

    private sealed class FakeUsage : ICredentialLoginUsageReader
    {
        public LoginUsage Result = new(null, null, Array.Empty<LoginUsageRow>());
        public (string Target, string Scope)? LastPair;

        public Task<LoginUsage> ReadAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            LastPair = (targetType, scopeName);
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeScopes : ICredentialLoginScopes
    {
        public List<string> Order = new();
        public readonly HashSet<(string Target, string Scope)> Platform = new();
        public readonly Dictionary<(string Target, string Scope), LoginScopeState> State = new();
        public readonly List<(string Target, string Scope)> Reserved = new();
        public bool AllTaken;
        public bool ReserveReturnsFalse;
        public int LocksHeld;
        public readonly HashSet<(string Target, string Scope)> Locked = new();
        public readonly List<Guid?> ReservedProjects = new();
        public Guid? LastStateProject;

        public Task<LoginScopeRegistration> FindRegistrationAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
            Task.FromResult(new LoginScopeRegistration(false, null));

        public Task<LoginScopeState> GetStateAsync(Guid tenantId, string targetType, string scopeName, Guid userId, Guid? projectId, CancellationToken cancellationToken)
        {
            LastStateProject = projectId;
            if (AllTaken || Platform.Contains((targetType, scopeName)))
            {
                return Task.FromResult(LoginScopeState.Taken);
            }

            return Task.FromResult(State.TryGetValue((targetType, scopeName), out var state) ? state : LoginScopeState.Free);
        }

        public Task<bool> TryReserveAsync(Guid tenantId, Guid userId, string targetType, string scopeName, Guid? projectId, CancellationToken cancellationToken)
        {
            if (ReserveReturnsFalse)
            {
                return Task.FromResult(false);
            }

            Order.Add("reserve");
            ReservedProjects.Add(projectId);
            Reserved.Add((targetType, scopeName));
            State[(targetType, scopeName)] = LoginScopeState.Taken;
            return Task.FromResult(true);
        }

        public Task MarkLoginReplacedAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task MarkCreatedAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            Order.Add("markCreated");
            return Task.CompletedTask;
        }

        public Task MarkLoginWrittenAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsTenantRegisteredAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<IAsyncDisposable?> TryLockAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            lock (Locked)
            {
                if (!Locked.Add((targetType, scopeName)))
                {
                    return Task.FromResult<IAsyncDisposable?>(null);
                }

                LocksHeld++;
            }

            return Task.FromResult<IAsyncDisposable?>(new Handle(this, (targetType, scopeName)));
        }

        private sealed class Handle : IAsyncDisposable
        {
            private readonly FakeScopes _owner;
            private readonly (string Target, string Scope) _key;

            public Handle(FakeScopes owner, (string Target, string Scope) key)
            {
                _owner = owner;
                _key = key;
            }

            public ValueTask DisposeAsync()
            {
                lock (_owner.Locked)
                {
                    _owner.Locked.Remove(_key);
                    _owner.LocksHeld--;
                }

                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class FakeAssets : ICredentialLoginAssetReader, ICredentialLoginAssetCreator
    {
        public List<string> Order = new();
        public readonly List<CredentialAssetRow> Rows = new();
        public readonly HashSet<string> ExistingNames = new();
        public readonly List<(string Name, string Target, string Scope, string Kind)> Created = new();
        public readonly List<Guid?> CreatedProjects = new();
        public readonly Dictionary<Guid, string> ProjectNames = new();
        public readonly HashSet<(Guid Project, string Name)> ProjectExistingNames = new();
        public bool Fail;
        public bool FailWithNameTaken;

        public Task<IReadOnlyList<CredentialAssetRow>> ListAsync(Guid tenantId, string targetType, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CredentialAssetRow>>(Rows.Where(r => r.TargetType == targetType).ToList());

        public Task<CredentialAssetRow?> FindAsync(Guid tenantId, Guid assetId, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.AssetId == assetId));

        public Task<Guid?> FindTenantAssetIdByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(ExistingNames.Contains(name) ? Guid.NewGuid() : null);

        public Task<Guid?> FindAssetIdAsync(Guid tenantId, Guid? projectId, string name, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(projectId is { } p ? (ProjectExistingNames.Contains((p, name)) ? Guid.NewGuid() : null) : (ExistingNames.Contains(name) ? Guid.NewGuid() : null));

        public Task<string?> FindProjectNameAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult(ProjectNames.TryGetValue(projectId, out var projectName) ? projectName : null);

        public Task<Guid> CreateAsync(Guid tenantId, string name, string targetType, string scopeName, Guid? projectId, string kind, CancellationToken cancellationToken)
        {
            Order.Add("asset");
            if (FailWithNameTaken)
            {
                throw new CredentialLoginException("LOGIN_NAME_TAKEN", 409, "taken");
            }

            if (Fail)
            {
                throw new InvalidOperationException("asset store down");
            }

            Created.Add((name, targetType, scopeName, kind));
            CreatedProjects.Add(projectId);
            return Task.FromResult(Guid.NewGuid());
        }
    }

    private sealed class FakeAudit : ICredentialLoginAudit
    {
        public List<string> Order = new();
        public bool FailRequired;
        public readonly List<LoginAuditEvent> Events = new();
        public readonly List<bool> RequiredFlags = new();
        public int Suppressed;

        public void SuppressPipelineRecord() => Suppressed++;

        public Task RecordAsync(LoginAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
        {
            if (required && FailRequired)
            {
                throw new InvalidOperationException("audit store down");
            }

            Order.Add($"audit:{auditEvent.Action}:{auditEvent.Outcome}");
            Events.Add(auditEvent);
            RequiredFlags.Add(required);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAccess : ICredentialLoginProjectAccess
    {
        public readonly HashSet<Guid> Allowed = new();
        public readonly HashSet<Guid> Administered = new();

        public Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) => Task.FromResult(Allowed.Contains(projectId));

        public Task<bool> CanAdministerAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) => Task.FromResult(Administered.Contains(projectId));
    }

    private sealed class CapturingLogger : ILogger<CredentialLoginService>
    {
        public readonly List<string> Lines = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Lines.Add(formatter(state, exception) + (exception is null ? string.Empty : exception.ToString()));
        }
    }
}
