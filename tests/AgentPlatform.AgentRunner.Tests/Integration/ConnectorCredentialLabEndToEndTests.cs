// File: ConnectorCredentialLabEndToEndTests.cs
// End-to-end proof of runtime secret delivery on the HttpApi engine (build-connector-credentials part 2, item 10), with NOTHING between the Runner and the
// vault seam doubled except the upstream:
//   * a PUBLISHED definition-backed tool (HttpApi connector, auth placement header X-Api-Key, credential scope invoke) in real SQL;
//   * the Runner's REAL session provider and Broker client: a Broker-audience service token minted per request for the run's tenant, a real lease request;
//   * a REAL Credential Broker process serving the key from the Development secret provider at the TENANT-BOUND path
//     credentials/<tenant>/httpapi/invoke (the same path StoreBackedSecretBackend reads for every static vault);
//   * the AP demo lab's ERP API semantics: GET /api/v1/vendors needs the X-Api-Key header, otherwise 401 problem+json; the response is a page
//     {items:[...], page, pageSize, total} (the lab's own shape). THE UPSTREAM HERE IS A LOOPBACK STAND-IN with those semantics, because the lab's API needs
//     the DemoLabErp database and the owner's generated lab key; RealLab_ runs the SAME scenario against a running lab when DEMOLAB_ERP_URL and
//     DEMOLAB_ERP_API_KEY are set (it ends immediately when they are not).
// Proven: the key reaches the upstream, one lease exists for the run and is revoked at step end, the Runner's delivery audit row and the Broker's grant row
// exist with the lease id, no value is in any table or log, and another tenant with the same scope name gets no credential.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The lab ERP scenario through the real Broker and the real Runner delivery path.</summary>
public sealed class ConnectorCredentialLabEndToEndTests
{
    private const string LabKey = "demolab-erp-key-3c9d71f0aa52";

    private static readonly object HeaderAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };

    private readonly ITestOutputHelper _output;

    /// <summary>Receives the xUnit output sink.</summary>
    /// <param name="output">The sink.</param>
    public ConnectorCredentialLabEndToEndTests(ITestOutputHelper output) => _output = output;

    /// <summary>The lab ERP's semantics: /api/v1/vendors needs X-Api-Key (constant-time compare), otherwise 401 problem+json; a page of vendors otherwise.</summary>
    private static Func<HttpListenerContext, SeenRequest, Task> LabErp(string expectedKey) => (context, seen) =>
    {
        var supplied = seen.Headers.TryGetValue("X-Api-Key", out var value) ? value : string.Empty;
        var ok = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)), SHA256.HashData(Encoding.UTF8.GetBytes(expectedKey)));
        return ok
            ? LoopbackServer.WriteAsync(context, 200, "application/json", "{\"items\":[{\"code\":\"V1001\",\"name\":\"Acme Supplies\"},{\"code\":\"V1002\",\"name\":\"Borealis Freight\"}],\"page\":1,\"pageSize\":25,\"total\":2}")
            : LoopbackServer.WriteAsync(context, 401, "application/problem+json", "{\"title\":\"Unauthorized\",\"detail\":\"A valid X-Api-Key header is required.\",\"status\":401}");
    };

    private static Action<IServiceCollection> RunnerAudit() => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
    };

    private static async Task<DefinitionRig> RigForAsync(AgentInvokeTestSupport.World world, Func<HttpListenerContext, SeenRequest, Task> upstream, SecretServingBrokerProcess broker, string? realOrigin = null, string? scope = null)
    {
        scope ??= world.Scope("invoke");
        var configure = new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress };
        var rig = await DefinitionRig.CreateAsync(
            upstream, scope: scope, auth: HeaderAuth, useRealSessions: true, basePath: "/api/v1", listPath: "/vendors", upstreamOrigin: realOrigin,
            configure: configure, replace: RunnerAudit(), existingWorld: world);

        // The Broker authorizes a scope only when the run's workflow version declared it (promotion does this in production).
        await DefinitionRig.ExecAsync(
            "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'HttpApi', @S FROM execution.RunHistory WHERE RunId = @R;",
            ("@R", rig.RunId), ("@S", scope));
        return rig;
    }

    private static async Task<string> TableTextAsync(string sql, Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@r", runId);
        await using var reader = await command.ExecuteReaderAsync();
        var text = new StringBuilder();
        while (await reader.ReadAsync())
        {
            for (var i = 0; i < reader.FieldCount; i++)
            {
                text.Append(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).Append('|');
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    /// <summary>The whole scenario against a stand-in or a real lab at <paramref name="realOrigin"/>.</summary>
    private async Task RunScenarioAsync(string key, string? realOrigin)
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = key }));
        await using var rig = await RigForAsync(world, LabErp(key), broker, realOrigin);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorCode + " " + outcome.ErrorMessage);
        var root = JsonDocument.Parse(outcome.ResultJson!).RootElement;
        Assert.True(root.GetProperty("rowCount").GetInt32() >= 1);
        Assert.DoesNotContain(key, outcome.ResultJson!, StringComparison.Ordinal);
        if (realOrigin is null)
        {
            Assert.Equal(key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        }

        // One lease for the run, issued to the Runner, revoked when the step ended (RevokedAt is set before the call returned).
        var leases = await TableTextAsync("SELECT LeaseId, RunId, TenantId, TargetType, ScopeName, IssuedToClientId, RevokedAt FROM security.CredentialLeases WHERE RunId = @r", rig.RunId);
        var leaseRows = leases.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(leaseRows);
        Assert.Contains("agent-runner", leases, StringComparison.Ordinal);
        Assert.False(leaseRows[0].EndsWith("null|", StringComparison.Ordinal), "the lease was not revoked at step end: " + leaseRows[0]);

        // Both audit records exist (Runner delivery and Broker grant) and carry the same lease id, and no value is in any of them.
        var audit = await TableTextAsync("SELECT EventType, Outcome, LeaseId, ScopeName, NodeId, Attributes, ReasonCode FROM audit.AuditEvents WHERE RunId = @r ORDER BY Sequence", rig.RunId);
        Assert.Contains("runner.connector.secret-delivered|Granted|", audit, StringComparison.Ordinal);
        Assert.Contains("broker.lease.granted|Granted|", audit, StringComparison.Ordinal);
        Assert.Contains("broker.lease.revoked|", audit, StringComparison.Ordinal);
        var leaseId = leaseRows[0].Split('|')[0];
        Assert.True(audit.Split(leaseId, StringSplitOptions.None).Length - 1 >= 3, "the Runner delivery, the Broker grant and the Broker revoke rows all carry the lease id");
        Assert.DoesNotContain(key, audit + leases, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(key, StringComparison.Ordinal));
        _output.WriteLine("lease " + leaseId + " delivered and revoked; key present nowhere in the lease table, the audit table or the Runner log.");
    }

    /// <summary>Header-placed key leased from the real Broker (Development provider, tenant-bound path) reaches the lab-shaped ERP API.</summary>
    [Fact]
    public Task LabErp_StandIn_IsAuthenticatedWithTheBrokerLeasedKey() => RunScenarioAsync(LabKey, realOrigin: null);

    /// <summary>The same scenario against a running demo lab ERP API; ends immediately unless DEMOLAB_ERP_URL and DEMOLAB_ERP_API_KEY name one.</summary>
    [Fact]
    public async Task RealLab_IsAuthenticatedWithTheBrokerLeasedKey()
    {
        var key = Environment.GetEnvironmentVariable("DEMOLAB_ERP_API_KEY");
        var origin = Environment.GetEnvironmentVariable("DEMOLAB_ERP_URL") ?? "http://127.0.0.1:6610";
        if (string.IsNullOrWhiteSpace(key))
        {
            _output.WriteLine("Skipped: set DEMOLAB_ERP_API_KEY (and DEMOLAB_ERP_URL, default http://127.0.0.1:6610) to run this against a running demo lab.");
            return;
        }

        await RunScenarioAsync(key, origin.TrimEnd('/'));
    }

    /// <summary>
    /// The upstream answers HTTP 500: the step fails, but the lease is still closed (RevokedAt set in security.CredentialLeases) and the Broker's
    /// broker.lease.revoked audit row exists for it (real Broker process, real SQL): a failing upstream never leaves a lease outstanding.
    /// </summary>
    [Fact]
    public async Task UpstreamServerError_StillRevokesTheLease_AndAuditsTheRevoke()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = LabKey }));
        await using var rig = await RigForAsync(
            world,
            (context, _) => LoopbackServer.WriteAsync(context, 500, "application/problem+json", "{\"title\":\"Internal Server Error\",\"status\":500}"),
            broker);

        var outcome = await rig.CallAsync();

        Assert.False(outcome.IsOk);
        var leases = await TableTextAsync("SELECT LeaseId, RevokedAt FROM security.CredentialLeases WHERE RunId = @r", rig.RunId);
        var leaseRows = leases.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(leaseRows);
        Assert.All(leaseRows, row => Assert.False(row.EndsWith("null|", StringComparison.Ordinal), "a lease stayed outstanding after the upstream failed: " + row));
        var audit = await TableTextAsync("SELECT EventType, Outcome, LeaseId FROM audit.AuditEvents WHERE RunId = @r ORDER BY Sequence", rig.RunId);
        Assert.Contains("broker.lease.revoked|", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(LabKey, StringComparison.Ordinal));
    }

    /// <summary>
    /// Another tenant with the SAME scope name gets no credential: the secret is bound to the first tenant, so the second tenant's step sends nothing.
    /// Since revision 3 of build-project-connections the Broker answers LOGIN_NOT_IN_VAULT here: every policy check passes for the second tenant, and
    /// the entry under ITS OWN tenant-bound name (credentials/&lt;second tenant&gt;/...) does not exist. The first tenant's entry is never read for it.
    /// </summary>
    [Fact]
    public async Task AnotherTenant_WithTheSameScopeName_GetsNoCredential()
    {
        var owner = await AgentInvokeTestSupport.CreateWorldAsync();
        // The second tenant builds a whole rig (published definition and tool), so it is Test Settings under its lock (Acme Corp is never cleaned); both use the owner's scope name.
        await using var settings = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings);
        var other = await AgentInvokeTestSupport.CreateLockedWorldAsync(settings);
        await using var broker = await SecretServingBrokerProcess.StartAsync(owner.TenantId, "HttpApi", owner.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = LabKey }));
        await using var ownerRig = await RigForAsync(owner, LabErp(LabKey), broker);
        await using var otherRig = await RigForAsync(other, LabErp(LabKey), broker, scope: owner.Scope("invoke"));

        Assert.True((await ownerRig.CallAsync()).IsOk);
        var refused = await otherRig.CallAsync();

        Assert.False(refused.IsOk);
        Assert.Equal("LOGIN_NOT_IN_VAULT", refused.ErrorCode);
        Assert.Empty(otherRig.Server.Requests);
        Assert.DoesNotContain(otherRig.Logs.Lines, line => line.Contains(LabKey, StringComparison.Ordinal));
    }
}
