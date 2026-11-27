// File: CredentialLoginServiceTests.cs
// build-browser-connection-wizard A4: the login service's ORDER and refusals over in-memory ports (the real SQL stores, the real Development file store and the HTTP routes are proven in
// CredentialLoginRealSqlTests, DevelopmentCredentialFileTests and CredentialLoginsHttpTests). Proven here: the happy path stores the secret ONCE under the derived scope and creates the
// asset; the audit Granted row is written FIRST and a failed audit write stores nothing (no vault write, no scope row, no asset); a REST connection, a bad field, a taken asset name, a
// missing store, a rate limit and an exhausted scope space are refused with their fixed codes and no vault write; scope collisions (platform list, written tenant row) take -2 to -99 and an
// unwritten reservation is reused; a vault or asset failure writes an Error row with a fixed code and leaves no live asset pointing at an overwritable scope; replace answers the same 404 for
// missing, foreign, unreachable-project, platform-list and unsupported-type assets; and no log line, audit record, exception message or ToString ever holds a username or password.

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Tests of CredentialLoginService over fakes.</summary>
public sealed class CredentialLoginServiceTests
{
    private const string Username = "alice-the-login";
    private const string Password = "S3cret!pw-value";

    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private sealed class Rig
    {
        public readonly FakeScopes Scopes = new();
        public readonly FakeAssets Assets = new();
        public readonly FakeVault Vault = new();
        public readonly FakeAudit Audit = new();
        public readonly FakeAccess Access = new();
        public readonly FakeUsage Usage = new();
        public readonly CapturingLogger Log = new();
        public readonly List<string> Order = new();
        public ICredentialLoginRateLimiter Limiter = new AlwaysAllow();
        public CredentialLoginService Service = null!;

        public Rig()
        {
            Scopes.Order = Order;
            Assets.Order = Order;
            Vault.Order = Order;
            Audit.Order = Order;
            Build();
        }

        public void Build() => Service = new CredentialLoginService(Scopes, Assets, Assets, Access, Vault, Audit, Limiter, Log, Usage);
    }

    private static LoginCredentials Creds() => new(Username, Password);

    private static async Task<CredentialLoginException> RefusedAsync(Task task) => await Assert.ThrowsAsync<CredentialLoginException>(() => task);

    private static void AssertNoSecretAnywhere(Rig rig, params string[] extra)
    {
        foreach (var text in rig.Log.Lines.Concat(rig.Audit.Events.Select(e => e.ToString() ?? string.Empty)).Concat(extra))
        {
            Assert.DoesNotContain(Username, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        }
    }

    /// <summary>Adding a login: audit Granted first, then the scope row, the secret, the written mark and the asset; the answer carries ids and names only.</summary>
    [Fact]
    public async Task Add_HappyPath_StoresOnce_InTheRightOrder()
    {
        var rig = new Rig();

        var stored = await rig.Service.AddAsync(Tenant, User, "browser", "Portal Login", "Portal login", Creds(), CancellationToken.None);

        Assert.Equal("Browser", stored.TargetType);
        Assert.Equal("portal-login", stored.ScopeName);
        Assert.Equal("Portal login", stored.LoginName);
        Assert.Equal(new[] { "audit:Stored:Granted", "reserve", "vault", "mark", "asset" }, rig.Order);
        var call = Assert.Single(rig.Vault.Calls);
        Assert.Equal((Tenant, "Browser", "portal-login"), (call.Tenant, call.Target, call.Scope));
        Assert.Equal((Username, Password), (call.Username, call.Password));
        Assert.Equal(("Browser", "portal-login"), (rig.Assets.Created.Single().Target, rig.Assets.Created.Single().Scope));
        Assert.True(rig.Audit.Events.Single().Outcome == LoginAuditOutcome.Granted);
        Assert.True(rig.Audit.RequiredFlags.Single());
        AssertNoSecretAnywhere(rig, stored.ToString()!);
    }

    /// <summary>The type decides the target type: SQL Server is Relational, a mailbox is Mailbox; REST (and anything else) is 400 LOGIN_TYPE_NOT_SUPPORTED with no write, audited Denied.</summary>
    [Theory]
    [InlineData("sql-server", "Relational")]
    [InlineData("mailbox", "Mailbox")]
    public async Task Add_TargetTypeIsDerivedFromTheConnectionType(string type, string target)
    {
        var rig = new Rig();
        var stored = await rig.Service.AddAsync(Tenant, User, type, "Erp", "Erp login", Creds(), CancellationToken.None);
        Assert.Equal(target, stored.TargetType);
    }

    /// <summary>REST is refused: no vault write, no scope row, no asset; a Denied audit row with the fixed code.</summary>
    [Fact]
    public async Task Add_RestConnection_IsRefused()
    {
        var rig = new Rig();

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "rest-api", "Crm", "Crm login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_TYPE_NOT_SUPPORTED", 400), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
        Assert.Empty(rig.Scopes.Reserved);
        Assert.Empty(rig.Assets.Created);
        var denied = Assert.Single(rig.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Denied, "LOGIN_TYPE_NOT_SUPPORTED"), (denied.Outcome, denied.ReasonCode));
        AssertNoSecretAnywhere(rig, error.Message);
    }

    /// <summary>A bad field is 400 LOGIN_INVALID naming the field only; nothing is written.</summary>
    [Theory]
    [InlineData("", "ok", "ok", "connectionName")]
    [InlineData("Portal", "", "ok", "loginName")]
    public async Task Add_InvalidNames_AreRefused(string connectionName, string loginName, string _, string field)
    {
        var rig = new Rig();
        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", connectionName, loginName, Creds(), CancellationToken.None));
        Assert.Equal(("LOGIN_INVALID", field), (error.Code, error.Field));
        Assert.Empty(rig.Vault.Calls);
    }

    /// <summary>A bad username or password is 400 LOGIN_INVALID naming the field; the message holds no value.</summary>
    [Theory]
    [InlineData("", "pw", "username")]
    [InlineData("alice", "", "password")]
    public async Task Add_InvalidCredentials_AreRefused_WithoutEchoing(string user, string password, string field)
    {
        var rig = new Rig();
        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", new LoginCredentials(user, password), CancellationToken.None));
        Assert.Equal(("LOGIN_INVALID", field), (error.Code, error.Field));
        Assert.DoesNotContain("pw", error.Message.Replace("password", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Empty(rig.Vault.Calls);
    }

    /// <summary>The audit Granted row is REQUIRED and first: when it cannot be written nothing is stored (no scope row, no vault write, no asset) and the failure propagates unchanged.</summary>
    [Fact]
    public async Task Add_WhenTheRequiredAuditFails_NothingIsStored()
    {
        var rig = new Rig();
        rig.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Empty(rig.Vault.Calls);
        Assert.Empty(rig.Scopes.Reserved);
        Assert.Empty(rig.Assets.Created);
    }

    /// <summary>A scope on the platform list, or a tenant row with a login written, is taken: the next free name is -2, then -3; the client never chooses it.</summary>
    [Fact]
    public async Task Add_CollisionsTakeASuffix_AndThePlatformListCannotBeSquatted()
    {
        var rig = new Rig();
        rig.Scopes.Platform.Add(("Browser", "portal-login"));
        rig.Scopes.State[("Browser", "portal-login-2")] = LoginScopeState.Taken;

        var stored = await rig.Service.AddAsync(Tenant, User, "browser", "Portal Login", "Portal login", Creds(), CancellationToken.None);

        Assert.Equal("portal-login-3", stored.ScopeName);
    }

    /// <summary>An earlier attempt that never wrote a login left an unwritten reservation: it is reused (no second reservation insert), so failures cannot exhaust the names.</summary>
    [Fact]
    public async Task Add_ReusesAnUnwrittenReservation()
    {
        var rig = new Rig();
        rig.Scopes.State[("Browser", "portal-login")] = LoginScopeState.ReservedUnwritten;

        var stored = await rig.Service.AddAsync(Tenant, User, "browser", "Portal Login", "Portal login", Creds(), CancellationToken.None);

        Assert.Equal("portal-login", stored.ScopeName);
        Assert.Empty(rig.Scopes.Reserved);
        Assert.Equal(1, rig.Scopes.Marked);
    }

    /// <summary>When -2 to -99 and the base are all taken the answer is 409 LOGIN_SCOPE_EXHAUSTED and nothing is stored.</summary>
    [Fact]
    public async Task Add_ExhaustedScopeSpace_Is409()
    {
        var rig = new Rig();
        rig.Scopes.AllTaken = true;

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_SCOPE_EXHAUSTED", 409), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
    }

    /// <summary>A shared asset of the same name is 409 LOGIN_NAME_TAKEN, before anything is stored or granted.</summary>
    [Fact]
    public async Task Add_NameTaken_IsRefusedBeforeAnyWrite()
    {
        var rig = new Rig();
        rig.Assets.ExistingNames.Add("Portal login");

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_NAME_TAKEN", 409), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
        Assert.Empty(rig.Scopes.Reserved);
        Assert.DoesNotContain(rig.Audit.Events, e => e.Outcome == LoginAuditOutcome.Granted);
    }

    /// <summary>No login store: 501 LOGIN_STORE_NOT_CONFIGURED with the platform-team message naming the derived scope; no rate-limit slot is spent; nothing is written.</summary>
    [Fact]
    public async Task Add_WithNoStore_Is501_WithThePlainMessage()
    {
        var rig = new Rig();
        rig.Vault.Can = false;
        var limiter = new CountingLimiter();
        rig.Limiter = limiter;
        rig.Build();

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal Login", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_STORE_NOT_CONFIGURED", 501), (error.Code, error.Status));
        Assert.Equal("This platform's vault does not take logins from the Console yet. Ask your platform team to store the login for portal-login.", error.Message);
        Assert.Equal(0, limiter.Count);
        Assert.Empty(rig.Vault.Calls);
        Assert.Equal(new CredentialLoginCapabilities(false, "LOGIN_STORE_NOT_CONFIGURED"), rig.Service.GetCapabilities());
    }

    /// <summary>The capabilities say canAdd true when a store exists.</summary>
    [Fact]
    public void Capabilities_WithAStore() => Assert.Equal(new CredentialLoginCapabilities(true, null), new Rig().Service.GetCapabilities());

    /// <summary>The rate limit is 429 LOGIN_RATE_LIMITED and stores nothing.</summary>
    [Fact]
    public async Task Add_RateLimited_Is429()
    {
        var rig = new Rig { Limiter = new SlidingWindowLoginRateLimiter(TimeProvider.System, perUser: 2) };
        rig.Build();
        await rig.Service.AddAsync(Tenant, User, "browser", "One", "One login", Creds(), CancellationToken.None);
        await rig.Service.AddAsync(Tenant, User, "browser", "Two", "Two login", Creds(), CancellationToken.None);

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Three", "Three login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_RATE_LIMITED", 429), (error.Code, error.Status));
        Assert.Equal(2, rig.Vault.Calls.Count);
    }

    /// <summary>A vault failure after the Granted row: Error row with a fixed code, 503 LOGIN_STORE_UNAVAILABLE, no asset, the scope stays unwritten (reusable); no secret in any message.</summary>
    [Fact]
    public async Task Add_VaultFailure_WritesAnErrorRow_AndLeavesNoAsset()
    {
        var rig = new Rig();
        rig.Vault.Fail = true;

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_STORE_UNAVAILABLE", 503), (error.Code, error.Status));
        var failure = rig.Audit.Events.Last();
        Assert.Equal((LoginAuditOutcome.Error, "VAULT_WRITE_FAILED"), (failure.Outcome, failure.ReasonCode));
        Assert.Empty(rig.Assets.Created);
        Assert.Equal(0, rig.Scopes.Marked);
        AssertNoSecretAnywhere(rig, error.Message);
    }

    /// <summary>An asset-creation failure after the vault write: Error row, and the scope is already marked written so no later add can overwrite a login that may be in use.</summary>
    [Fact]
    public async Task Add_AssetFailure_WritesAnErrorRow_AfterMarkingTheScopeWritten()
    {
        var rig = new Rig();
        rig.Assets.Fail = true;

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal("LOGIN_FAILED", error.Code);
        Assert.Equal(1, rig.Scopes.Marked);
        Assert.Equal((LoginAuditOutcome.Error, "ASSET_CREATE_FAILED"), (rig.Audit.Events.Last().Outcome, rig.Audit.Events.Last().ReasonCode));
        AssertNoSecretAnywhere(rig, error.Message);
    }

    /// <summary>A name taken by a concurrent writer at asset creation is 409 LOGIN_NAME_TAKEN with an Error row (not LOGIN_FAILED).</summary>
    [Fact]
    public async Task Add_NameTakenAtCreation_IsReportedAsNameTaken()
    {
        var rig = new Rig();
        rig.Assets.FailWithNameTaken = true;

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_NAME_TAKEN", 409), (error.Code, error.Status));
        Assert.Equal((LoginAuditOutcome.Error, "LOGIN_NAME_TAKEN"), (rig.Audit.Events.Last().Outcome, rig.Audit.Events.Last().ReasonCode));
    }

    /// <summary>A lost race on the scope row after the Granted row is 409 LOGIN_SCOPE_CONFLICT with an Error row and no vault write.</summary>
    [Fact]
    public async Task Add_LostScopeRace_Is409_WithoutAVaultWrite()
    {
        var rig = new Rig();
        rig.Scopes.ReserveReturnsFalse = true;

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));

        Assert.Equal(("LOGIN_SCOPE_CONFLICT", 409), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
        Assert.Equal((LoginAuditOutcome.Error, "SCOPE_CONFLICT"), (rig.Audit.Events.Last().Outcome, rig.Audit.Events.Last().ReasonCode));
    }

    private static Rig RigWithAsset(out Guid assetId, string target = "Browser", string scope = "portal-login", Guid? project = null, bool tenantRegistered = true)
    {
        var rig = new Rig();
        assetId = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(assetId, "Portal login", project, target, scope, 2));
        if (tenantRegistered)
        {
            rig.Scopes.Registered.Add((target, scope));
        }

        return rig;
    }

    /// <summary>Replace: audit Granted first, then the vault write, then the written mark; no new scope row and no new asset.</summary>
    [Fact]
    public async Task Replace_HappyPath()
    {
        var rig = RigWithAsset(out var assetId);

        await rig.Service.ReplaceAsync(Tenant, User, assetId, Creds(), true, CancellationToken.None);

        Assert.Equal(new[] { "audit:Replaced:Granted", "vault", "mark" }, rig.Order);
        Assert.Equal(assetId, rig.Audit.Events.Single().AssetId);
        Assert.Empty(rig.Assets.Created);
        AssertNoSecretAnywhere(rig);
    }

    /// <summary>Replace answers the SAME 404 for a missing or foreign asset, a platform-list scope, a type that takes no login and a project the caller cannot reach.</summary>
    [Fact]
    public async Task Replace_EveryMiss_IsTheSame404()
    {
        var project = Guid.NewGuid();
        var cases = new List<(Rig Rig, Guid Id)>();
        var missing = new Rig();
        cases.Add((missing, Guid.NewGuid()));
        var platform = RigWithAsset(out var platformId, tenantRegistered: false);
        platform.Scopes.Platform.Add(("Browser", "portal-login"));
        cases.Add((platform, platformId));
        var rest = RigWithAsset(out var restId, target: "HttpApi", scope: "invoke");
        cases.Add((rest, restId));
        var unreachable = RigWithAsset(out var unreachableId, project: project);
        unreachable.Access.Allowed.Clear();
        cases.Add((unreachable, unreachableId));

        foreach (var (rig, id) in cases)
        {
            var error = await RefusedAsync(rig.Service.ReplaceAsync(Tenant, User, id, Creds(), true, CancellationToken.None));
            Assert.Equal(("NOT_FOUND", 404), (error.Code, error.Status));
            Assert.Empty(rig.Vault.Calls);
        }

        var reachable = RigWithAsset(out var reachableId, project: project);
        reachable.Access.Allowed.Add(project);
        await reachable.Service.ReplaceAsync(Tenant, User, reachableId, Creds(), true, CancellationToken.None);
        Assert.Single(reachable.Vault.Calls);
    }

    /// <summary>Replace with no store is 501 naming the scope; a failing required audit stores nothing; a vault failure is an Error row and 503.</summary>
    [Fact]
    public async Task Replace_StoreAuditAndVaultFailures()
    {
        var noStore = RigWithAsset(out var a);
        noStore.Vault.Can = false;
        Assert.Equal("LOGIN_STORE_NOT_CONFIGURED", (await RefusedAsync(noStore.Service.ReplaceAsync(Tenant, User, a, Creds(), true, CancellationToken.None))).Code);

        var auditDown = RigWithAsset(out var b);
        auditDown.Audit.FailRequired = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => auditDown.Service.ReplaceAsync(Tenant, User, b, Creds(), true, CancellationToken.None));
        Assert.Empty(auditDown.Vault.Calls);

        var vaultDown = RigWithAsset(out var c);
        vaultDown.Vault.Fail = true;
        var error = await RefusedAsync(vaultDown.Service.ReplaceAsync(Tenant, User, c, Creds(), true, CancellationToken.None));
        Assert.Equal(("LOGIN_STORE_UNAVAILABLE", 503), (error.Code, error.Status));
        Assert.Equal((LoginAuditOutcome.Error, "VAULT_WRITE_FAILED"), (vaultDown.Audit.Events.Last().Outcome, vaultDown.Audit.Events.Last().ReasonCode));
        AssertNoSecretAnywhere(vaultDown, error.Message);
    }

    /// <summary>Replace validates the credentials before it looks anything up.</summary>
    [Fact]
    public async Task Replace_InvalidCredentials_Is400()
    {
        var rig = RigWithAsset(out var id);
        var error = await RefusedAsync(rig.Service.ReplaceAsync(Tenant, User, id, new LoginCredentials("", "x"), true, CancellationToken.None));
        Assert.Equal(("LOGIN_INVALID", "username"), (error.Code, error.Field));
    }

    /// <summary>The list shows tenant-wide assets and project assets the caller can reach, by name, with no value; another type is 400.</summary>
    [Fact]
    public async Task List_FiltersByProjectReach_AndNeverReturnsAValue()
    {
        var rig = new Rig();
        var reachable = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        rig.Access.Allowed.Add(reachable);
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "B shared", null, "Browser", "b-shared", 1));
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "A project", reachable, "Browser", "a-project", 0));
        rig.Assets.Rows.Add(new CredentialAssetRow(Guid.NewGuid(), "C hidden", hidden, "Browser", "c-hidden", 0));

        var list = await rig.Service.ListAsync(Tenant, User, "browser", CancellationToken.None);

        Assert.Equal(new[] { "A project", "B shared" }, list.Select(l => l.Name).ToArray());
        Assert.Equal("LOGIN_TYPE_NOT_SUPPORTED", (await RefusedAsync(rig.Service.ListAsync(Tenant, User, "rest-api", CancellationToken.None))).Code);
    }

    /// <summary>The credentials object prints a fixed marker (no value through ToString or string interpolation).</summary>
    [Fact]
    public void LoginCredentials_PrintsAFixedMarker()
    {
        var text = $"{Creds()}";
        Assert.Equal("[redacted login]", text);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
    }

    private static Rig RigWithActiveAsset(out Guid assetId, int active)
    {
        var rig = new Rig();
        assetId = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(assetId, "Portal login", null, "Browser", "portal-login", active, active));
        rig.Scopes.Registered.Add(("Browser", "portal-login"));
        return rig;
    }

    /// <summary>SE-L01: replacing a login an Active connection uses needs connectors.publish (403 PUBLISH_REQUIRED, audited Denied with the count, nothing written); with it, the replace goes through, the Granted row carries the count and the replaced marker is written; a pair used by Drafts only needs no publish.</summary>
    [Fact]
    public async Task Replace_OfAPairUsedByAnActiveConnection_NeedsPublish_AndAuditsTheCount()
    {
        var denied = RigWithActiveAsset(out var id, 2);
        var error = await RefusedAsync(denied.Service.ReplaceAsync(Tenant, User, id, Creds(), false, CancellationToken.None));
        Assert.Equal(("PUBLISH_REQUIRED", 403), (error.Code, error.Status));
        Assert.Empty(denied.Vault.Calls);
        Assert.Equal(0, denied.Scopes.Replaced);
        var row = Assert.Single(denied.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Denied, "PUBLISH_REQUIRED", 2), (row.Outcome, row.ReasonCode, row.ActiveConnectionCount));
        AssertNoSecretAnywhere(denied, error.Message);

        var allowed = RigWithActiveAsset(out var id2, 3);
        await allowed.Service.ReplaceAsync(Tenant, User, id2, Creds(), true, CancellationToken.None);
        Assert.Single(allowed.Vault.Calls);
        Assert.Equal(1, allowed.Scopes.Replaced);
        Assert.Equal(0, allowed.Scopes.Marked);
        var granted = Assert.Single(allowed.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Granted, 3), (granted.Outcome, granted.ActiveConnectionCount));

        var draftsOnly = RigWithActiveAsset(out var id3, 0);
        await draftsOnly.Service.ReplaceAsync(Tenant, User, id3, Creds(), false, CancellationToken.None);
        Assert.Single(draftsOnly.Vault.Calls);
    }

    /// <summary>SE-L03: an add whose scope lock is held by another add is 409 LOGIN_SCOPE_CONFLICT with no vault write; the lock of a finished add is released on success AND on a vault failure.</summary>
    [Fact]
    public async Task Add_WhenTheScopeLockIsHeld_IsAConflict_AndTheLockIsReleasedOnEveryPath()
    {
        var held = new Rig();
        held.Scopes.Locked.Add(("Browser", "portal"));
        var error = await RefusedAsync(held.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));
        Assert.Equal(("LOGIN_SCOPE_CONFLICT", 409), (error.Code, error.Status));
        Assert.Empty(held.Vault.Calls);

        var ok = new Rig();
        await ok.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None);
        Assert.Equal((1, 0), (ok.Scopes.LocksTaken, ok.Scopes.LocksHeld));

        var failed = new Rig();
        failed.Vault.Fail = true;
        await RefusedAsync(failed.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));
        Assert.Equal(0, failed.Scopes.LocksHeld);

        var assetFailed = new Rig();
        assetFailed.Assets.Fail = true;
        await RefusedAsync(assetFailed.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None));
        Assert.Equal(0, assetFailed.Scopes.LocksHeld);
    }

    /// <summary>SE-L03: while the first add's vault write is blocked, a second add of the same name finds the reservation unwritten, cannot take the lock and gets LOGIN_SCOPE_CONFLICT: exactly one vault write ever happens for the scope.</summary>
    [Fact]
    public async Task Add_TwoConcurrentAddsOfTheSameName_OnlyOneWrites()
    {
        var rig = new Rig();
        rig.Vault.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Vault.Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), CancellationToken.None);
        await rig.Vault.Entered.Task;

        var second = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Other login", Creds(), CancellationToken.None));
        Assert.Equal(("LOGIN_SCOPE_CONFLICT", 409), (second.Code, second.Status));

        rig.Vault.Gate.SetResult();
        var stored = await first;
        Assert.Equal("portal", stored.ScopeName);
        Assert.Single(rig.Vault.Calls);
        Assert.Equal(0, rig.Scopes.LocksHeld);
    }

    /// <summary>SE-L05: refused attempts are budgeted per user: the first N each answer their own refusal and write a Denied row; the next is 429 LOGIN_RATE_LIMITED with NO audit row (the pipeline's own record is suppressed); another user is unaffected.</summary>
    [Fact]
    public async Task Refusals_BeyondTheBudget_Are429_WithoutAuditRows()
    {
        var rig = new Rig();
        rig.Limiter = new SlidingWindowLoginRateLimiter(TimeProvider.System, perUserRefusals: 3);
        rig.Build();

        for (var i = 0; i < 3; i++)
        {
            var refused = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", string.Empty, "Portal login", Creds(), CancellationToken.None));
            Assert.Equal("LOGIN_INVALID", refused.Code);
        }

        Assert.Equal(3, rig.Audit.Events.Count(e => e.Outcome == LoginAuditOutcome.Denied));
        var over = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", string.Empty, "Portal login", Creds(), CancellationToken.None));
        Assert.Equal(("LOGIN_RATE_LIMITED", 429), (over.Code, over.Status));
        Assert.Equal(3, rig.Audit.Events.Count);
        Assert.Equal(1, rig.Audit.Suppressed);
        var overReplace = await RefusedAsync(rig.Service.ReplaceAsync(Tenant, User, Guid.NewGuid(), Creds(), true, CancellationToken.None));
        Assert.Equal("LOGIN_RATE_LIMITED", overReplace.Code);

        var other = await RefusedAsync(rig.Service.AddAsync(Tenant, Guid.NewGuid(), "browser", string.Empty, "Portal login", Creds(), CancellationToken.None));
        Assert.Equal("LOGIN_INVALID", other.Code);
    }

    // ------------------------------------------------------------------ fakes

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
        public int Count { get; private set; }

        public bool TryAcquire(Guid tenantId, Guid userId)
        {
            Count++;
            return true;
        }

        public bool RefusalBudgetExhausted(Guid userId) => false;

        public void RecordRefusal(Guid userId)
        {
        }
    }

    // ------------------------------------------------------------------ build-project-connections: project logins, replace rules, usage

    private static readonly Guid Project = Guid.NewGuid();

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

    /// <summary>D7: a login for a project derives its scope from "project name + connection name", registers the PROJECT on the scope row, creates the asset IN the project, and the audit rows carry the project id; no value anywhere.</summary>
    [Fact]
    public async Task Add_ForAProject_DerivesFromProjectAndConnection_RegistersTheProject_AndCreatesTheAssetInTheProject()
    {
        var rig = ProjectRig();

        var stored = await rig.Service.AddAsync(Tenant, User, "sql-server", "Erp DB", "Finance Erp login", Creds(), Project, CancellationToken.None);

        Assert.Equal(("Relational", "finance-erp-db"), (stored.TargetType, stored.ScopeName));
        Assert.Equal(new Guid?[] { Project }, rig.Scopes.ReservedProjects);
        Assert.Equal(Project, rig.Scopes.LastStateProject);
        Assert.Equal(new Guid?[] { Project }, rig.Assets.CreatedProjects);
        var granted = Assert.Single(rig.Audit.Events, e => e.Outcome == LoginAuditOutcome.Granted);
        Assert.Equal(Project, granted.ProjectId);
        Assert.True(rig.Audit.RequiredFlags.First());
        AssertNoSecretAnywhere(rig, stored.ToString()!);
    }

    /// <summary>D7: a project the caller cannot reach and a missing project are the same 404 (audited Denied with the project id); nothing is stored.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Add_ForAProject_UnreachableOrMissing_Is404(bool missing)
    {
        var rig = ProjectRig(access: missing);
        if (missing)
        {
            rig.Assets.ProjectNames.Clear();
        }

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), Project, CancellationToken.None));

        Assert.Equal(("NOT_FOUND", 404), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
        Assert.Empty(rig.Scopes.Reserved);
        var denied = Assert.Single(rig.Audit.Events);
        Assert.Equal((LoginAuditOutcome.Denied, Project), (denied.Outcome, denied.ProjectId));
    }

    /// <summary>D7: a member who reaches the project but does not administer it is 403 PROJECT_ADMIN_REQUIRED, audited Denied, nothing stored.</summary>
    [Fact]
    public async Task Add_ForAProject_ByAMemberWhoIsNotAdmin_Is403()
    {
        var rig = ProjectRig(administer: false);

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), Project, CancellationToken.None));

        Assert.Equal(("PROJECT_ADMIN_REQUIRED", 403), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
        Assert.Equal("PROJECT_ADMIN_REQUIRED", Assert.Single(rig.Audit.Events).ReasonCode);
    }

    /// <summary>D7: the login name must be free in the project AND at tenant level (a project asset of the same name would shadow a shared one).</summary>
    [Fact]
    public async Task Add_ForAProject_NameTakenInTheProject_Is409()
    {
        var rig = ProjectRig();
        rig.Assets.ProjectExistingNames.Add((Project, "Finance login"));

        var error = await RefusedAsync(rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Finance login", Creds(), Project, CancellationToken.None));

        Assert.Equal(("LOGIN_NAME_TAKEN", 409), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
    }

    /// <summary>SE-P03: the state read carries the caller and the project, so an add can reuse only ITS OWN unwritten reservation for the SAME project.</summary>
    [Fact]
    public async Task Add_PassesTheCallerAndProjectToTheStateRead()
    {
        var rig = ProjectRig();
        await rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login", Creds(), null, CancellationToken.None);
        Assert.Null(rig.Scopes.LastStateProject);
        await rig.Service.AddAsync(Tenant, User, "browser", "Portal", "Portal login 2", Creds(), Project, CancellationToken.None);
        Assert.Equal(Project, rig.Scopes.LastStateProject);
    }

    private static Rig RigWithProjectLogin(out Guid assetId, Guid? registeredFor = null, bool tenantLevel = false, int active = 0)
    {
        var rig = ProjectRig();
        assetId = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(assetId, "Finance login", tenantLevel ? null : Project, "Relational", "finance-erp", 1, active));
        rig.Scopes.Registered.Add(("Relational", "finance-erp"));
        rig.Scopes.Registrations[("Relational", "finance-erp")] = registeredFor ?? (tenantLevel ? null : Project);
        return rig;
    }

    /// <summary>SE-P04: a project admin without connectors.manage may replace a login that was added for that same project; the secret is written once.</summary>
    [Fact]
    public async Task Replace_ByAProjectAdminWithoutManage_WorksForTheirOwnProjectLogin()
    {
        var rig = RigWithProjectLogin(out var assetId);

        await rig.Service.ReplaceAsync(Tenant, User, assetId, Creds(), canPublish: false, canManage: false, CancellationToken.None);

        Assert.Single(rig.Vault.Calls);
        Assert.Equal(Project, rig.Audit.Events.Single(e => e.Outcome == LoginAuditOutcome.Granted).ProjectId);
    }

    /// <summary>SE-P04: without connectors.manage every other case is the SAME 403 FORBIDDEN: not an admin, a pair registered for another project, a tenant login, a missing asset. Nothing is written.</summary>
    [Theory]
    [InlineData("notAdmin")]
    [InlineData("registeredElsewhere")]
    [InlineData("tenantLogin")]
    [InlineData("missing")]
    public async Task Replace_WithoutManage_IsForbidden_Otherwise(string scenario)
    {
        var otherProject = Guid.NewGuid();
        var rig = scenario switch
        {
            "registeredElsewhere" => RigWithProjectLogin(out _, registeredFor: otherProject),
            "tenantLogin" => RigWithProjectLogin(out _, tenantLevel: true),
            _ => RigWithProjectLogin(out _),
        };
        if (scenario == "notAdmin")
        {
            rig.Access.Administered.Clear();
        }

        var assetId = scenario == "missing" ? Guid.NewGuid() : rig.Assets.Rows.Single().AssetId;
        var error = await RefusedAsync(rig.Service.ReplaceAsync(Tenant, User, assetId, Creds(), canPublish: true, canManage: false, CancellationToken.None));

        Assert.Equal(("FORBIDDEN", 403), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
    }

    /// <summary>D7: a login a link uses (the reader's active count now includes approved links) needs connectors.publish to replace, for a manage holder and for a project admin alike; with publish it works.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replace_OfALoginAnApprovedLinkUses_NeedsPublish(bool canManage)
    {
        var rig = RigWithProjectLogin(out var assetId, active: 1);

        var error = await RefusedAsync(rig.Service.ReplaceAsync(Tenant, User, assetId, Creds(), canPublish: false, canManage: canManage, CancellationToken.None));
        Assert.Equal(("PUBLISH_REQUIRED", 403), (error.Code, error.Status));
        Assert.Empty(rig.Vault.Calls);
        var denied = rig.Audit.Events.Single(e => e.Outcome == LoginAuditOutcome.Denied);
        Assert.Equal((1, Project), (denied.ActiveConnectionCount, denied.ProjectId));

        await rig.Service.ReplaceAsync(Tenant, User, assetId, Creds(), canPublish: true, canManage: canManage, CancellationToken.None);
        Assert.Single(rig.Vault.Calls);
        AssertNoSecretAnywhere(rig, error.Message);
    }

    /// <summary>A6 usage: name, kind label, scope, who changed it last and every connection and link; never a value.</summary>
    [Fact]
    public async Task Usage_ReturnsTheLoginsPlaces_ByPair()
    {
        var rig = RigWithProjectLogin(out var assetId);
        var connection = Guid.NewGuid();
        rig.Usage.Result = new LoginUsage(
            new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), "Pat Example",
            new[] { new LoginUsageRow(connection, "Erp DB", "sql-server", "Finance", "Approved", "link"), new LoginUsageRow(connection, "Erp DB", "sql-server", null, "WaitingForApproval", "connection") });

        var view = await rig.Service.GetUsageAsync(Tenant, User, assetId, canViewAgents: true, canSeeSharedUsage: true, CancellationToken.None);

        Assert.Equal(("Finance login", "Credential", "project"), (view.Name, view.KindLabel, view.Scope));
        Assert.Equal("Pat Example", view.LastChangedByName);
        Assert.Equal(2, view.Connections.Count);
        Assert.Equal(("Relational", "finance-erp"), rig.Usage.LastPair);
        AssertNoSecretAnywhere(rig, view.ToString()!);
    }

    /// <summary>SE-A07 / SE-A08: the asset is resolved first (every miss, including a non-login type, is the same 404 whatever the caller holds); then agents.view is required; a shared asset also needs a managing permission.</summary>
    [Fact]
    public async Task Usage_ResolvesTheAssetFirst_ThenRequiresAgentsView_AndForSharedAManagingPermission()
    {
        var rig = RigWithProjectLogin(out var assetId);
        var missing = await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, Guid.NewGuid(), canViewAgents: false, canSeeSharedUsage: false, CancellationToken.None));
        Assert.Equal(("NOT_FOUND", 404), (missing.Code, missing.Status));

        // A project member with agents.view (no managing permission) sees a project asset; without agents.view the answer is 403.
        rig.Access.Administered.Clear();
        var view = await rig.Service.GetUsageAsync(Tenant, User, assetId, canViewAgents: true, canSeeSharedUsage: false, CancellationToken.None);
        Assert.Equal("Finance login", view.Name);
        var noView = await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, assetId, canViewAgents: false, canSeeSharedUsage: true, CancellationToken.None));
        Assert.Equal(("FORBIDDEN", 403), (noView.Code, noView.Status));

        // A project the caller cannot reach: the same 404 as a missing asset, whatever they hold.
        rig.Access.Allowed.Clear();
        var hidden = await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, assetId, canViewAgents: true, canSeeSharedUsage: true, CancellationToken.None));
        Assert.Equal(("NOT_FOUND", 404), (hidden.Code, hidden.Status));

        // A shared asset: agents.view alone is 403; with a managing permission it is visible.
        var shared = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(shared, "Shared login", null, "Relational", "shared-erp", 0, 0));
        var sharedDenied = await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, shared, canViewAgents: true, canSeeSharedUsage: false, CancellationToken.None));
        Assert.Equal(("FORBIDDEN", 403), (sharedDenied.Code, sharedDenied.Status));
        var sharedView = await rig.Service.GetUsageAsync(Tenant, User, shared, canViewAgents: true, canSeeSharedUsage: true, CancellationToken.None);
        Assert.Equal("shared", sharedView.Scope);

        // SE-A08: a Credential asset whose target type takes no login is the same 404, before any permission check.
        var odd = Guid.NewGuid();
        rig.Assets.Rows.Add(new CredentialAssetRow(odd, "Odd credential", null, "HttpApi", "odd-scope", 0, 0));
        var nonLogin = await RefusedAsync(rig.Service.GetUsageAsync(Tenant, User, odd, canViewAgents: false, canSeeSharedUsage: false, CancellationToken.None));
        Assert.Equal(("NOT_FOUND", 404), (nonLogin.Code, nonLogin.Status));
    }

    /// <summary>Revision cycle 1 (SE-P08): a link of a project the caller cannot reach shows the project name "Another project" (one row per connection once masked); a reachable project and a connection's own row keep theirs; no project id leaves the service.</summary>
    [Fact]
    public async Task Usage_MasksTheProjectNameOfALinkTheCallerCannotReach()
    {
        var rig = RigWithProjectLogin(out var assetId, tenantLevel: true);
        var connection = Guid.NewGuid();
        var other = Guid.NewGuid();
        var another = Guid.NewGuid();
        rig.Access.Allowed.Add(Project);
        rig.Usage.Result = new LoginUsage(
            null, null,
            new[]
            {
                new LoginUsageRow(connection, "Erp DB", "sql-server", "Finance", "Approved", "link", Project),
                new LoginUsageRow(connection, "Erp DB", "sql-server", "Secret Project A", "Approved", "link", other),
                new LoginUsageRow(connection, "Erp DB", "sql-server", "Secret Project B", "Approved", "link", another),
                new LoginUsageRow(connection, "Erp DB", "sql-server", null, "Approved", "connection"),
            });

        var view = await rig.Service.GetUsageAsync(Tenant, User, assetId, canViewAgents: true, canSeeSharedUsage: true, CancellationToken.None);

        Assert.Equal(new[] { "Finance", CredentialLoginService.AnotherProject, null }, view.Connections.Select(c => c.ProjectName).ToArray());
        Assert.All(view.Connections, c => Assert.Null(c.ProjectId));
        Assert.DoesNotContain("Secret Project", string.Join(" ", view.Connections.Select(c => c.ProjectName)));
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
        public readonly HashSet<(string Target, string Scope)> Registered = new();
        public readonly Dictionary<(string Target, string Scope), LoginScopeState> State = new();
        public readonly List<(string Target, string Scope)> Reserved = new();
        public int Marked;
        public bool AllTaken;
        public bool ReserveReturnsFalse;
        public int Replaced;
        public int LocksHeld;
        public int LocksTaken;
        public readonly HashSet<(string Target, string Scope)> Locked = new();

        public readonly List<Guid?> ReservedProjects = new();
        public readonly Dictionary<(string Target, string Scope), Guid?> Registrations = new();
        public Guid? LastStateProject;

        public Task<LoginScopeRegistration> FindRegistrationAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
            Task.FromResult(Registrations.TryGetValue((targetType, scopeName), out var project) ? new LoginScopeRegistration(true, project) : new LoginScopeRegistration(false, null));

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
            State[(targetType, scopeName)] = LoginScopeState.ReservedUnwritten;
            return Task.FromResult(true);
        }

        public Task MarkLoginReplacedAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            Order.Add("mark");
            Replaced++;
            return Task.CompletedTask;
        }

        public Task<IAsyncDisposable?> TryLockAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            lock (Locked)
            {
                if (!Locked.Add((targetType, scopeName)))
                {
                    return Task.FromResult<IAsyncDisposable?>(null);
                }

                LocksHeld++;
                LocksTaken++;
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

        public Task MarkLoginWrittenAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            Order.Add("mark");
            Marked++;
            return Task.CompletedTask;
        }

        public Task<bool> IsTenantRegisteredAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
            Task.FromResult(Registered.Contains((targetType, scopeName)));
    }

    private sealed class FakeAssets : ICredentialLoginAssetReader, ICredentialLoginAssetCreator
    {
        public List<string> Order = new();
        public readonly List<CredentialAssetRow> Rows = new();
        public readonly HashSet<string> ExistingNames = new();
        public readonly List<(string Name, string Target, string Scope)> Created = new();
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

        public Task<Guid> CreateAsync(Guid tenantId, string name, string targetType, string scopeName, Guid? projectId, CancellationToken cancellationToken)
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

            Created.Add((name, targetType, scopeName));
            CreatedProjects.Add(projectId);
            return Task.FromResult(Guid.NewGuid());
        }
    }

    private sealed class FakeVault : ICredentialLoginVault
    {
        public List<string> Order = new();
        public bool Can = true;
        public bool Fail;
        public TaskCompletionSource? Gate;
        public TaskCompletionSource? Entered;
        public readonly List<(Guid Tenant, string Target, string Scope, string? Username, string? Password)> Calls = new();

        public bool CanStore => Can;

        public async Task StoreAsync(Guid tenantId, string targetType, string scopeName, LoginCredentials credentials, CancellationToken cancellationToken)
        {
            Order.Add("vault");
            Entered?.TrySetResult();
            if (Gate is not null)
            {
                await Gate.Task.ConfigureAwait(false);
            }

            if (Fail)
            {
                throw new IOException("vault unreachable for " + credentials.Username + " " + credentials.Password); // a hostile message: the service must never surface it
            }

            Calls.Add((tenantId, targetType, scopeName, credentials.Username, credentials.Password));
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
