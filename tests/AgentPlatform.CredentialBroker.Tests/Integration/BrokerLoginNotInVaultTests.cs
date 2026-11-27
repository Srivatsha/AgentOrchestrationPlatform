// File: BrokerLoginNotInVaultTests.cs
// build-project-connections revision 3 (R3-B3, R3-B5; SE-R03, SE-R04, SE-R05), over the REAL Credential Broker host, the REAL EF stores and the REAL Development vault on the test database named
// by AGENTPLATFORM_TEST_DATABASE (migration 0071 applied):
//   * LoginNotInVault: a run lease whose link login is not in the vault is 403 LOGIN_NOT_IN_VAULT with a fixed detail (no pair, no entry name, no link id), the denial is audited before the 403 (the
//     legacy row and the platform trail), no lease record exists; it is decided ONLY after every policy check (a project with no link is still PROJECT_NOT_LINKED, an unlisted operation still
//     OPERATION_NOT_ALLOWED, even when the entry is missing); an intake cycle lease follows the same rule; the endpoint of a granted lease is unchanged.
//   * The presence worker (CredentialPresenceService over the real store): Present and Absent from the real Development file/configuration, with NO value in any audit row; re-validation before any
//     vault call (an unregistered pair, a requester who is not a user of the tenant and a pair that is not one name segment end Failed / Unknown and the checker is never called); an error from the
//     checker is Unknown, never Absent; a Pending row older than five minutes is closed Failed / Unknown and frees the one-Pending slot; the atomic claim never hands the same row to two workers;
//     completing a row the stale close already ended changes nothing.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

/// <summary>Run and intake cycle leases whose login is not in the vault.</summary>
public sealed class BrokerLoginNotInVaultTests : IClassFixture<ProjectLinkFixture>
{
    private const string Destination = "https://link.example.test/v1";
    private const string Missing = "login-missing-from-vault";

    private readonly ProjectLinkFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed (its Development vault holds no entry named <see cref="Missing"/>).</param>
    public BrokerLoginNotInVaultTests(ProjectLinkFixture fixture) => _f = fixture;

    private async Task<Guid> NewConnectionAsync()
    {
        var test = await ProbeTestData.SeedTestAsync(_f.Base.TenantId, revisionStatus: "Active", baseUrl: Destination);
        return await HostBindingData.ActivateConnectionWithoutLinkAsync(test);
    }

    private async Task<HttpResponseMessage> LeaseAsync(SeededRun run, Guid connectionId, string? operationKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId = run.RunId, targetType = "HttpApi", scopeName = "probe-key", connectionId, operationKey }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(run.TenantId) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    private static async Task<(string Code, string Text)> DeniedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        return (body.RootElement.GetProperty("code").GetString()!, text);
    }

    private static async Task<List<(string Type, string? Reason)>> TrailAsync(Guid runId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode FROM audit.AuditEvents WHERE RunId = @R AND EventType LIKE 'broker.lease.%' ORDER BY Sequence;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<(string, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>The link's login is not in the vault: 403 LOGIN_NOT_IN_VAULT, a fixed detail, no lease, the denial audited (legacy row and platform trail), nothing about the entry in the body.</summary>
    [Fact]
    public async Task RunLease_WhenTheLoginIsNotInTheVault_IsDenied_AfterEveryPolicyCheck()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", Missing);
        var run = await LinkTestData.SeedProjectRunAsync(_f.Base, _f.ProjectA, ProjectLinkFixture.Own);

        var (code, text) = await DeniedAsync(await LeaseAsync(run, connection));

        Assert.Equal("LOGIN_NOT_IN_VAULT", code);
        Assert.Equal("The login for this connection is not in the vault yet.", JsonDocument.Parse(text).RootElement.GetProperty("detail").GetString());
        Assert.DoesNotContain(Missing, text);
        Assert.DoesNotContain("credentials/", text);
        Assert.DoesNotContain(_f.Base.TenantId.ToString("D"), text);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run.RunId));
        var legacy = Assert.Single(await BrokerTestData.ReadAuditAsync(run.RunId));
        Assert.StartsWith("Deny|", legacy);
        var trail = Assert.Single(await TrailAsync(run.RunId));
        Assert.Equal(("broker.lease.denied", "LoginNotInVault"), trail);
    }

    /// <summary>SE-R05 ordering: a caller that fails a policy check never learns whether the entry exists. No link is PROJECT_NOT_LINKED and an unlisted operation OPERATION_NOT_ALLOWED, with the entry missing.</summary>
    [Fact]
    public async Task PolicyDenialsComeFirst_TheCallerLearnsNothingAboutTheEntry()
    {
        var connection = await NewConnectionAsync();
        await LinkTestData.SeedLinkAsync(_f.Base.TenantId, connection, _f.ProjectA, "HttpApi", Missing, "Selected", new[] { "listed-op" });

        var noLink = await LinkTestData.SeedProjectRunAsync(_f.Base, _f.ProjectC, ProjectLinkFixture.Own);
        Assert.Equal("PROJECT_NOT_LINKED", (await DeniedAsync(await LeaseAsync(noLink, connection))).Code);

        var linked = await LinkTestData.SeedProjectRunAsync(_f.Base, _f.ProjectA, ProjectLinkFixture.Own);
        Assert.Equal("OPERATION_NOT_ALLOWED", (await DeniedAsync(await LeaseAsync(linked, connection, "other-op"))).Code);
        Assert.Equal("LOGIN_NOT_IN_VAULT", (await DeniedAsync(await LeaseAsync(linked, connection, "listed-op"))).Code);
    }

    /// <summary>An intake cycle lease follows its project link like a run lease: a missing mailbox login is 403 LOGIN_NOT_IN_VAULT, with no lease.</summary>
    [Fact]
    public async Task IntakeCycleLease_WhenTheLoginIsNotInTheVault_IsLoginNotInVault()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Base.TenantId, linkScopeName: "mailbox-missing-from-vault");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials/probe") { Content = JsonContent.Create(new { intakeCycleId = cycle }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(_f.Base.TenantId) { ClientId = "agent-runner" }));
        var (code, text) = await DeniedAsync(await _f.Client.SendAsync(request));

        Assert.Equal("LOGIN_NOT_IN_VAULT", code);
        Assert.DoesNotContain("mailbox-missing-from-vault", text);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(cycle));
    }
}

/// <summary>A host whose presence worker is driven by the test (the poll is off) and whose checker can be scripted.</summary>
public sealed class PresenceFixture : IAsyncLifetime
{
    /// <summary>The Development vault entry that exists (a Mailbox login).</summary>
    public const string Present = "pres-present";

    /// <summary>The vault marker that must never appear in any audit row.</summary>
    public const string Marker = "VAULT-VALUE-NEVER-READ-9931";

    /// <summary>The tenant (from a seeded run).</summary>
    public Guid TenantId { get; private set; }

    /// <summary>A user of the tenant.</summary>
    public Guid User { get; private set; }

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>Counts every vault question when a scripted checker is used (null: the real Development backend answers).</summary>
    public ScriptedChecker? Checker { get; set; }

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        var run = await BrokerTestData.SeedRunAsync(900, "Running", ProbeTestData.Scope);
        TenantId = run.TenantId;
        User = await LinkTestData.NewUserAsync();
        await LinkTestData.ExecAsync("INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T, @U);", ("@T", TenantId), ("@U", User));
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            builder.UseSetting($"Secrets:Development:credentials/{TenantId:D}/Mailbox/{Present}", "{\"username\":\"ap@example.test\",\"password\":\"" + Marker + "\"}");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.UseSetting("CredentialBrokerPolicy:PresencePollInterval", "00:00:00");
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ISecretPresenceChecker>(sp => new SwitchableChecker(this));
            });
        });
        _ = Factory.Server;
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Factory.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Runs one pass of the worker in a fresh scope.</summary>
    /// <returns>How many claimed rows the pass closed.</returns>
    public async Task<int> RunOnceAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CredentialPresenceService>().RunOnceAsync(100, CancellationToken.None);
    }

    /// <summary>Inserts a Pending row for the tenant.</summary>
    /// <param name="scope">The scope name.</param>
    /// <param name="requestedBy">The requester.</param>
    /// <param name="requestedAt">When it was requested (UTC).</param>
    /// <returns>The check id.</returns>
    public async Task<Guid> QueueAsync(string scope, Guid? requestedBy = null, DateTime? requestedAt = null)
    {
        var id = Guid.NewGuid();
        await LinkTestData.ExecAsync(
            "INSERT INTO security.CredentialPresenceChecks (CheckId, TenantId, TargetType, ScopeName, RequestedBy, RequestedAt) VALUES (@I, @T, N'Mailbox', @S, @U, @At);",
            ("@I", id), ("@T", TenantId), ("@S", scope), ("@U", requestedBy ?? User), ("@At", requestedAt ?? DateTime.UtcNow));
        return id;
    }

    /// <summary>Registers a Mailbox pair for the tenant.</summary>
    /// <param name="scope">The scope name.</param>
    public Task RegisterAsync(string scope) => LinkTestData.RegisterScopeAsync(TenantId, "Mailbox", scope, null);

    /// <summary>Reads (status, result, checkedAt present) of a check.</summary>
    /// <param name="id">The check id.</param>
    /// <returns>The row.</returns>
    public static async Task<(string Status, string? Result, bool Checked, bool Claimed)> ReadAsync(Guid id)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [Status], Result, CheckedAt, ClaimedAt FROM security.CredentialPresenceChecks WHERE CheckId = @I;";
        command.Parameters.AddWithValue("@I", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), !reader.IsDBNull(2), !reader.IsDBNull(3));
    }

    /// <summary>A checker the test scripts: counts calls and answers or throws.</summary>
    public sealed class ScriptedChecker
    {
        /// <summary>Gets the pairs asked about.</summary>
        public List<(string Target, string Scope)> Calls { get; } = new();

        /// <summary>Gets or sets the answer (null makes it throw).</summary>
        public PresenceResult? Answer { get; set; } = PresenceResult.Present;
    }

    private sealed class SwitchableChecker : ISecretPresenceChecker
    {
        private readonly PresenceFixture _owner;
        private ISecretPresenceChecker? _real;

        public SwitchableChecker(PresenceFixture owner) => _owner = owner;

        public Task<PresenceResult> CheckAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            if (_owner.Checker is { } scripted)
            {
                scripted.Calls.Add((targetType, scopeName));
                return scripted.Answer is { } answer ? Task.FromResult(answer) : throw new InvalidOperationException("vault client blew up with a vault message");
            }

            _real ??= BuildReal();
            return _real.CheckAsync(tenantId, targetType, scopeName, cancellationToken);
        }

        private ISecretPresenceChecker BuildReal()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Secrets:Development:credentials/{_owner.TenantId:D}/Mailbox/{Present}"] = "{\"username\":\"ap@example.test\",\"password\":\"" + Marker + "\"}",
            }).Build();
            var store = new AgentPlatform.Secrets.Adapters.Development.DevelopmentSecretStore(configuration, true, TimeProvider.System);
            return new AgentPlatform.CredentialBroker.Infrastructure.ExternalServices.StoreBackedSecretBackend(store, TimeProvider.System);
        }
    }
}

/// <summary>The presence worker over the real store and a real Development vault.</summary>
public sealed class CredentialPresenceServiceTests : IClassFixture<PresenceFixture>
{
    private readonly PresenceFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The host.</param>
    public CredentialPresenceServiceTests(PresenceFixture fixture)
    {
        _f = fixture;
        _f.Checker = null;
    }

    private static string Name() => "ps" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>Present for an entry in the vault, Absent for one that is not; both Done with a CheckedAt; the platform audit holds checkId and result and NEVER the value, the entry name or a path.</summary>
    [Fact]
    public async Task PresentAndAbsent_FromTheRealVault_WithNoValueInAnyAuditRow()
    {
        await _f.RegisterAsync(PresenceFixture.Present);
        var absent = Name();
        await _f.RegisterAsync(absent);
        var presentId = await _f.QueueAsync(PresenceFixture.Present);
        var absentId = await _f.QueueAsync(absent);

        await _f.RunOnceAsync();

        var present = await PresenceFixture.ReadAsync(presentId);
        Assert.Equal(("Done", "Present", true, true), present);
        Assert.Equal(("Done", "Absent", true, true), await PresenceFixture.ReadAsync(absentId));

        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Attributes, ScopeName, TargetType, ReasonCode, Outcome FROM audit.AuditEvents WHERE EventType = N'credentials.login.vault-checked' AND TenantId = @T AND JSON_VALUE(Attributes, '$.checkId') IN (@A, @B);";
        command.Parameters.AddWithValue("@T", _f.TenantId);
        command.Parameters.AddWithValue("@A", presentId.ToString("D"));
        command.Parameters.AddWithValue("@B", absentId.ToString("D"));
        var rows = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : reader.GetValue(i).ToString())));
            }
        }

        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Contains("\"result\":\"Present\"", StringComparison.Ordinal) && r.Contains(PresenceFixture.Present, StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Contains("\"result\":\"Absent\"", StringComparison.Ordinal));
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain(PresenceFixture.Marker, r);
            Assert.DoesNotContain("credentials/", r);
            Assert.DoesNotContain("ap@example.test", r);
        });
    }

    /// <summary>SE-R03: an unregistered pair, a requester who is not a user of the tenant and a pair that is not one name segment end Failed / Unknown and the checker is never called.</summary>
    [Fact]
    public async Task EveryRowIsRevalidated_BeforeAnyVaultCall()
    {
        _f.Checker = new PresenceFixture.ScriptedChecker();
        var unregistered = Name();
        var strangerScope = Name();
        await _f.RegisterAsync(strangerScope);
        var badSegmentScope = "bad.segment";
        var stranger = await LinkTestData.NewUserAsync(); // exists, but is not a user of this tenant

        var a = await _f.QueueAsync(unregistered);
        var b = await _f.QueueAsync(strangerScope, requestedBy: stranger);
        var c = await _f.QueueAsync(badSegmentScope);

        await _f.RunOnceAsync();

        foreach (var id in new[] { a, b, c })
        {
            Assert.Equal(("Failed", "Unknown", true, true), await PresenceFixture.ReadAsync(id));
        }

        Assert.DoesNotContain(_f.Checker.Calls, call => call.Scope == unregistered || call.Scope == strangerScope || call.Scope == badSegmentScope);
    }

    /// <summary>An error from the vault check is Unknown, NEVER Absent, and the message of the failure is not kept anywhere.</summary>
    [Fact]
    public async Task ACheckerError_IsUnknown_NeverAbsent()
    {
        _f.Checker = new PresenceFixture.ScriptedChecker { Answer = null };
        var scope = Name();
        await _f.RegisterAsync(scope);
        var id = await _f.QueueAsync(scope);

        await _f.RunOnceAsync();

        Assert.Equal(("Done", "Unknown", true, true), await PresenceFixture.ReadAsync(id));
        Assert.Contains(_f.Checker.Calls, call => call.Scope == scope);
    }

    /// <summary>A Pending row older than five minutes is closed Failed / Unknown without a vault call and the one-Pending slot is free again.</summary>
    [Fact]
    public async Task AStalePendingRow_IsClosed_AndFreesTheSlot()
    {
        _f.Checker = new PresenceFixture.ScriptedChecker();
        var scope = Name();
        await _f.RegisterAsync(scope);
        var stale = await _f.QueueAsync(scope, requestedAt: DateTime.UtcNow.AddMinutes(-10));

        await _f.RunOnceAsync();

        Assert.Equal(("Failed", "Unknown", true, false), await PresenceFixture.ReadAsync(stale));
        Assert.DoesNotContain(_f.Checker.Calls, call => call.Scope == scope);
        var fresh = await _f.QueueAsync(scope); // would violate the one-Pending index if the stale row still held the slot
        await _f.RunOnceAsync();
        Assert.Equal("Done", (await PresenceFixture.ReadAsync(fresh)).Status);
    }

    /// <summary>The claim is atomic: two workers claiming at once never take the same row; completing a row the stale close already ended changes nothing.</summary>
    [Fact]
    public async Task TheClaimIsAtomic_AndACompletedRowIsNeverOverwritten()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            ids.Add(await _f.QueueAsync(Name()));
        }

        async Task<IReadOnlyList<PresenceCheckClaim>> ClaimAsync()
        {
            await using var scope = _f.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IPresenceCheckStore>().ClaimAsync(100, CancellationToken.None);
        }

        var results = await Task.WhenAll(ClaimAsync(), ClaimAsync(), ClaimAsync());
        var claimed = results.SelectMany(r => r).Select(c => c.CheckId).ToList();

        Assert.Equal(claimed.Count, claimed.Distinct().Count());
        Assert.All(ids, id => Assert.Contains(id, claimed));

        await using var scope2 = _f.Factory.Services.CreateAsyncScope();
        var store = scope2.ServiceProvider.GetRequiredService<IPresenceCheckStore>();
        Assert.True(await store.CompleteAsync(ids[0], PresenceResult.Present, CancellationToken.None));
        Assert.False(await store.CompleteAsync(ids[0], PresenceResult.Absent, CancellationToken.None));
        Assert.False(await store.FailAsync(ids[0], CancellationToken.None));
        Assert.Equal(("Done", "Present"), (await PresenceFixture.ReadAsync(ids[0])) is var row ? (row.Status, row.Result) : default);
        await store.FailAsync(ids[1], CancellationToken.None);
        Assert.Equal(("Failed", "Unknown"), (await PresenceFixture.ReadAsync(ids[1])) is var failed ? (failed.Status, failed.Result) : default);
    }
}
