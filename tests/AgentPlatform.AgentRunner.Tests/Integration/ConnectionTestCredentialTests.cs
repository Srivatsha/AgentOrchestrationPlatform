// File: ConnectionTestCredentialTests.cs
// The credentialed "Test connection" end to end (build-connector-credentials part 3), with nothing between the Runner's ConnectionTestWorker and the vault seam
// doubled except the upstream:
//   * a real connection (Active revision, credential scope HttpApi/invoke) of a real definition whose manifest declares auth apiKey in the X-Api-Key header;
//   * the worker's REAL Broker client: a Broker-audience service token for the claimed row's tenant, a REAL run-less probe lease (POST /credentials/probe) from a
//     REAL Credential Broker process serving the key from the Development secret provider at the tenant-bound path;
//   * a loopback upstream that answers 200 only with the right X-Api-Key and 401 otherwise.
// Proven: the leased key reaches the upstream and the test completes OK; a wrong vault value completes HTTP_STATUS 401; the lease is revoked afterwards in every
// case; a lease that cannot be issued, a placement the HTTP engine refuses (database-login) and a failed required audit write all end with the same generic
// CONNECT_FAILED and NOTHING sent; and the key is present in no table row, audit row or Runner log.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The credentialed connection test through the real Broker and the real worker.</summary>
[Collection("ConnectionTestWorkers")]
public sealed class ConnectionTestCredentialTests
{
    private const string Key = "probe-key-7d41c2e09b6a";

    private static readonly object HeaderAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };

    private static Func<HttpListenerContext, SeenRequest, Task> RequiresKey(string expected) => (context, seen) =>
    {
        var supplied = seen.Headers.TryGetValue("X-Api-Key", out var value) ? value : string.Empty;
        var ok = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        return ok
            ? LoopbackServer.WriteAsync(context, 200, "application/json", "{\"ok\":true}")
            : LoopbackServer.WriteAsync(context, 401, "application/problem+json", "{\"title\":\"Unauthorized\",\"status\":401}");
    };

    private static Action<IServiceCollection> RunnerAudit(IConnectorSecretDeliveryAudit? replacement = null) => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
        if (replacement is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(replacement));
        }
    };

    private static async Task<DefinitionRig> RigAsync(AgentInvokeTestSupport.World world, Func<HttpListenerContext, SeenRequest, Task> upstream, SecretServingBrokerProcess broker, object auth, IConnectorSecretDeliveryAudit? audit = null)
    {
        var configure = new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress };
        return await DefinitionRig.CreateAsync(upstream, scope: "invoke", auth: auth, useRealSessions: true, basePath: "/api/v1", listPath: "/vendors", configure: configure, replace: RunnerAudit(audit), existingWorld: world);
    }

    /// <summary>Requests a test through the same store the Platform API uses, claims exactly that row (this tenant only) and completes it.</summary>
    private static async Task<Guid> RunTestAsync(DefinitionRig rig, Guid? revisionId = null)
    {
        var store = new SqlConnectionStore(SqlTestSupport.ConnectionString);
        var testId = (await store.InsertTestAsync(rig.World.TenantId, rig.Checker, rig.ConnectionId, revisionId ?? rig.RevisionId, default)).TestId;
        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        var claim = await worker.ClaimAsync(default, rig.World.TenantId);
        Assert.NotNull(claim);
        Assert.Equal(testId, claim!.TestId);
        await worker.CompleteAsync(claim, default);
        return testId;
    }

    private static async Task<List<string>> RowsAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var text = new StringBuilder();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                text.Append(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).Append('|');
            }

            rows.Add(text.ToString());
        }

        return rows;
    }

    private static async Task<(string Status, string? Code, string? HttpStatus)> ResultAsync(Guid testId)
    {
        var row = Assert.Single(await RowsAsync("SELECT Status, ResultCode, HttpStatus FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))).Split('|');
        return (row[0], row[1] == "null" ? null : row[1], row[2] == "null" ? null : row[2]);
    }

    private static Task<List<string>> LeasesAsync(Guid testId) =>
        RowsAsync("SELECT LeaseId, RunId, TenantId, TargetType, ScopeName, IssuedToClientId, RevokedAt FROM security.CredentialLeases WHERE ConnectionTestId = @I", ("@I", testId));

    private static Task<List<string>> AuditAsync(Guid testId) =>
        RowsAsync("SELECT EventType, Outcome, ReasonCode, LeaseId, RunId, NodeId, ScopeName, Attributes FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.connectionTestId') = @I ORDER BY Sequence", ("@I", testId.ToString("D")));

    /// <summary>The leased key reaches the upstream, the test completes OK with status 200, the lease is revoked afterwards, both audit records exist, and the key is nowhere.</summary>
    [Fact]
    public async Task LeasedKey_AuthenticatesTheProbe_AndTheLeaseIsRevoked()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, HeaderAuth);

        var testId = await RunTestAsync(rig);

        Assert.Equal(("Completed", "OK", "200"), await ResultAsync(testId));
        var request = Assert.Single(rig.Server.Requests);
        Assert.Equal(Key, request.Headers["X-Api-Key"]);
        var lease = Assert.Single(await LeasesAsync(testId)).Split('|');
        Assert.Equal("null", lease[1]);
        Assert.Equal(world.TenantId.ToString(), lease[2].ToLowerInvariant());
        Assert.Equal(("HttpApi", world.Scope("invoke"), "agent-runner"), (lease[3], lease[4], lease[5]));
        Assert.NotEqual("null", lease[6]);

        var audit = string.Join("\n", await AuditAsync(testId));
        Assert.Contains("broker.probe.granted|Granted|", audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|", audit, StringComparison.Ordinal);
        Assert.Contains("broker.lease.revoked|Granted|", audit, StringComparison.Ordinal);
        Assert.Contains(lease[0], audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("connection-test", audit, StringComparison.Ordinal);

        var everything = audit + string.Join("\n", await RowsAsync("SELECT * FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))) + string.Join("\n", await LeasesAsync(testId));
        Assert.DoesNotContain(Key, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal));
    }

    /// <summary>A vault value the upstream rejects completes HTTP_STATUS 401 (the generic "unauthorised" answer), and the lease is still revoked.</summary>
    [Fact]
    public async Task WrongVaultValue_IsHttpStatus401_AndTheLeaseIsRevoked()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        const string wrong = "wrong-key-0b8a5d33f1c2";
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = wrong }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, HeaderAuth);

        var testId = await RunTestAsync(rig);

        Assert.Equal(("Completed", "HTTP_STATUS", "401"), await ResultAsync(testId));
        Assert.NotEqual("null", Assert.Single(await LeasesAsync(testId)).Split('|')[6]);
        Assert.DoesNotContain(wrong, string.Join("\n", await AuditAsync(testId)) + string.Join("\n", await RowsAsync("SELECT * FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))), StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(wrong, StringComparison.Ordinal));
    }

    /// <summary>CC-F02: an unsubmitted DRAFT revision (no maker-checker review) at a destination the scope is NOT approved for (another server) is probed WITHOUT a credential: no lease is requested, the upstream sees no key, and its own 401 shows as HTTP_STATUS 401. (At the approved destination itself a Draft gets the credential, Option 2: see DraftCredentialedTestTests.)</summary>
    [Fact]
    public async Task DraftRevision_IsProbedWithoutACredential()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var other = LoopbackServer.Start(RequiresKey(Key));
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, HeaderAuth);
        // A second revision of the same connection, still a Draft (an Active revision cannot go back to Draft), with the same credential scope but ANOTHER base URL (the other server).
        var draftId = Guid.NewGuid();
        await RowsAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) SELECT @N, ConnectionId, TenantId, 2, N'Draft', @B, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy FROM connectors.ConnectionRevisions WHERE RevisionId = @R", ("@N", draftId), ("@R", rig.RevisionId), ("@B", other.Origin + "/api/v1"));

        var testId = await RunTestAsync(rig, draftId);

        Assert.Equal(("Completed", "HTTP_STATUS", "401"), await ResultAsync(testId));
        var request = Assert.Single(other.Requests);
        Assert.False(request.Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(await LeasesAsync(testId));
        Assert.DoesNotContain("broker.probe", string.Join("\n", await AuditAsync(testId)), StringComparison.Ordinal);
    }

    /// <summary>A lease the Broker cannot issue (the vault holds a secret for another tenant only) is the generic CONNECT_FAILED; nothing is sent and no lease record remains outstanding.</summary>
    [Fact]
    public async Task LeaseThatCannotBeIssued_IsAGenericFailure_AndNothingIsSent()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        var otherTenant = await AgentInvokeTestSupport.CreateForeignWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(otherTenant.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, HeaderAuth);

        var testId = await RunTestAsync(rig);

        Assert.Equal(("Completed", "CONNECT_FAILED", null), await ResultAsync(testId));
        Assert.Empty(rig.Server.Requests);
        Assert.DoesNotContain(await LeasesAsync(testId), row => row.EndsWith("null|", StringComparison.Ordinal));
        Assert.Contains("runner.connector.secret-delivered|Error|LeaseFailed|", string.Join("\n", await AuditAsync(testId)), StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal));
    }

    /// <summary>A placement the HTTP engine refuses (database-login) is the generic CONNECT_FAILED before any lease or socket, audited as PlacementUnsupported.</summary>
    [Fact]
    public async Task DatabaseLoginPlacement_IsAGenericFailure_WithNoLeaseAndNoSocket()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { username = "u", password = "p-4f7d" }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, new { type = "databaseLogin", placement = new { @in = "database-login" } });

        var testId = await RunTestAsync(rig);

        Assert.Equal(("Completed", "CONNECT_FAILED", null), await ResultAsync(testId));
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(await LeasesAsync(testId));
        Assert.Contains("runner.connector.secret-delivered|Error|PlacementUnsupported|", string.Join("\n", await AuditAsync(testId)), StringComparison.Ordinal);
    }

    /// <summary>When the REQUIRED delivery audit write fails nothing is sent (no record, no delivery), the result is CONNECT_FAILED and the lease is revoked.</summary>
    [Fact]
    public async Task FailedDeliveryAudit_SendsNothing_AndStillRevokes()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        var failing = new FailingDeliveryAudit();
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, HeaderAuth, failing);

        var testId = await RunTestAsync(rig);

        Assert.Equal(("Completed", "CONNECT_FAILED", null), await ResultAsync(testId));
        Assert.Empty(rig.Server.Requests);
        Assert.True(failing.Attempts >= 1);
        Assert.NotEqual("null", Assert.Single(await LeasesAsync(testId)).Split('|')[6]);
    }
}
