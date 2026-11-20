// File: DraftCredentialedTestTests.cs
// Controls W12 and W14 (Runner and Broker part) of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.2 and 5.3): the credentialed test of a
// DRAFT connection revision, end to end with nothing between the Runner's ConnectionTestWorker and the vault seam doubled except the upstream:
//   * a real connection with a real Draft revision whose credential scope HttpApi/invoke belongs to a tenant of the real test database;
//   * the REAL worker, the REAL host policy over the REAL list tables (migration 0053), a REAL Credential Broker process serving the key from the Development secret provider at the
//     tenant-bound path, and a loopback upstream that answers 200 only with the right X-Api-Key;
//   * the allowed-hosts list of the scope set up the way the Admin routes do: an entry added by one person and approved by another.
// Proven: a Draft on a LISTED host is tested WITH its credential (Broker lease, delivery audit, lease revoked, response preview is a type skeleton) and the row says CredentialMode Used;
// a Draft on an unlisted host, or on a scope with no list, is tested WITHOUT the credential (no lease, the upstream sees no key, CredentialMode HostNotAllowed or NoAllowedHosts) and the
// refusal is audited with its code; EVERY redirect, same host included, is REDIRECT_NOT_FOLLOWED and the other server saw nothing; the request path is cleared when the row completes;
// and the key, the Location value, the vault path and the token are in no row, audit record or log line.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.Integration.HostBindingSupport;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The credentialed test of a Draft revision, through the real Broker, host policy and worker.</summary>
[Collection("ConnectionTestWorkers")]
public sealed class DraftCredentialedTestTests
{
    private const string Key = "draft-key-5c2e91a40d7b";
    private const string RedirectMarker = "/redirect-target-marker-31ac";

    private static readonly object HeaderAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };

    /// <summary>An upstream that answers 200 only when the X-Api-Key header carries the expected key (compared in constant time) and its own 401 otherwise.</summary>
    private static Func<HttpListenerContext, SeenRequest, Task> RequiresKey(string expected) => (context, seen) =>
    {
        var supplied = seen.Headers.TryGetValue("X-Api-Key", out var value) ? value : string.Empty;
        var ok = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        return ok
            ? LoopbackServer.WriteAsync(context, 200, "application/json", "{\"vendors\":[{\"id\":7,\"name\":\"MARKER-VENDOR-NAME\"}],\"total\":1}")
            : LoopbackServer.WriteAsync(context, 401, "application/problem+json", "{\"title\":\"Unauthorized\",\"status\":401}");
    };

    /// <summary>Registers the real platform audit components for the Runner on the test database.</summary>
    private static Action<IServiceCollection> RunnerAudit() => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
    };

    private static readonly object QueryAuth = new { type = "apiKey", placement = new { @in = "query", name = "zq" } };

    private static async Task<DefinitionRig> RigAsync(AgentInvokeTestSupport.World world, Func<HttpListenerContext, SeenRequest, Task> upstream, SecretServingBrokerProcess broker, object? auth = null)
    {
        var configure = new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress, ["AgentToolkit:AllowedHosts:1"] = "127.0.0.1" };
        return await DefinitionRig.CreateAsync(upstream, scope: "invoke", auth: auth ?? HeaderAuth, useRealSessions: true, basePath: "/api/v1", listPath: "/vendors", configure: configure, replace: RunnerAudit(), existingWorld: world);
    }

    /// <summary>Requests a test through the store the Platform API uses, claims exactly that row and completes it.</summary>
    private static async Task<Guid> RunTestAsync(DefinitionRig rig, Guid revisionId, ConnectionTestSpec spec)
    {
        var store = new SqlConnectionStore(SqlTestSupport.ConnectionString);
        var testId = (await store.InsertTestAsync(rig.World.TenantId, rig.Checker, rig.ConnectionId, revisionId, spec, default)).TestId;
        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        var claim = await worker.ClaimAsync(default, rig.World.TenantId);
        Assert.NotNull(claim);
        Assert.Equal(testId, claim!.TestId);
        await worker.CompleteAsync(claim, default);
        return testId;
    }

    /// <summary>Reads a test row's status, result code, HTTP status, credential mode, preview and remaining path.</summary>
    private static async Task<(string Status, string? Code, string? HttpStatus, string? Mode, string? Preview, string? Path)> ResultAsync(Guid testId)
    {
        var row = Assert.Single(await RowsAsync("SELECT Status, ResultCode, HttpStatus, CredentialMode, PreviewJson, RequestPath FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))).Split('|');
        string? Nullable(string text) => text == "null" ? null : text;
        return (row[0], Nullable(row[1]), Nullable(row[2]), Nullable(row[3]), Nullable(row[4]), Nullable(row[5]));
    }

    /// <summary>Reads the probe leases the Broker recorded for a test.</summary>
    private static Task<List<string>> LeasesAsync(Guid testId) =>
        RowsAsync("SELECT LeaseId, RunId, TenantId, TargetType, ScopeName, IssuedToClientId, RevokedAt FROM security.CredentialLeases WHERE ConnectionTestId = @I", ("@I", testId));

    /// <summary>Collects every audit record, row, lease and log line of a test into one text, so a test can prove a value appears nowhere.</summary>
    private static async Task<string> EverythingAsync(DefinitionRig rig, Guid testId) =>
        string.Join("\n", await TestAuditAsync(testId))
        + string.Join("\n", await RowsAsync("SELECT * FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)))
        + string.Join("\n", await RowsAsync("SELECT Attributes FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.connectionTestId') = @I", ("@I", testId.ToString("D"))))
        + string.Join("\n", await LeasesAsync(testId))
        + string.Join("\n", rig.Logs.Lines);

    /// <summary>W12: a Draft on a LISTED host is tested WITH the credential: the upstream sees the key, the row says Used, a lease was issued and revoked, the preview is a skeleton, and the path is cleared.</summary>
    [Fact]
    public async Task ListedHost_SendsCredential()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);

        var testId = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors?page=1"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "200", "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.Null(result.Path);
        var request = Assert.Single(rig.Server.Requests);
        Assert.Equal(Key, request.Headers["X-Api-Key"]);
        Assert.Equal("/api/v1/vendors?page=1", request.PathAndQuery);
        var lease = Assert.Single(await LeasesAsync(testId)).Split('|');
        Assert.NotEqual("null", lease[6]); // revoked
        Assert.Equal("{\"vendors\":[{\"id\":\"<number>\",\"name\":\"<string>\"}],\"total\":\"<number>\"}", result.Preview);
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("broker.probe.granted|Granted|null|Draft|Listed|", audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|Listed|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.Contains("broker.lease.revoked|Granted|", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER-VENDOR-NAME", await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>W12: a Draft on a host that is NOT on the bound list is tested WITHOUT the credential: no lease, the upstream sees no key and answers its own 401, the row says HostNotAllowed.</summary>
    [Fact]
    public async Task UnlistedHost_NoCredential_PlainMessage()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "other.example.test", 443); // the scope is bound, but not to the revision's host
        var draft = await NewDraftAsync(rig);

        var testId = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "HTTP_STATUS", "401", "HostNotAllowed"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.False(Assert.Single(rig.Server.Requests).Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(await LeasesAsync(testId));
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("runner.connector.secret-delivered|Error|HostNotListed|null|Refused|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("broker.probe", audit, StringComparison.Ordinal);
    }

    /// <summary>W12: a Draft on a scope that has NO list is tested without the credential (NoAllowedHosts), exactly as CC-F02 did; the existing test DraftRevision_IsProbedWithoutACredential is this case.</summary>
    [Fact]
    public async Task UnboundScope_NoCredential()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig);

        var testId = await RunTestAsync(rig, draft, ConnectionTestSpec.Reachability);

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "HTTP_STATUS", "401", "NoAllowedHosts"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.False(Assert.Single(rig.Server.Requests).Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(await LeasesAsync(testId));
        Assert.Contains("runner.connector.secret-delivered|Error|NoListDraft|null|Refused|", string.Join("\n", await TestAuditAsync(testId)), StringComparison.Ordinal);
    }

    /// <summary>W12: an ACTIVE revision on an unbound scope keeps today's behaviour (the credential is used) and the delivery says NoListLegacyAllow.</summary>
    [Fact]
    public async Task ActiveOnUnboundScope_UsesTheCredential_AndSaysLegacy()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);

        var testId = await RunTestAsync(rig, rig.RevisionId, ConnectionTestSpec.Reachability);

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "200", "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("broker.probe.granted|Granted|null|Active|NoListLegacyAllow|", audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|NoListLegacyAllow|", audit, StringComparison.Ordinal);
    }

    /// <summary>W12 (QA-A04, every redirect status 301, 302, 303, 307, 308): a redirect to a path of the SAME host is refused too (it could reach a path nobody reviewed): REDIRECT_NOT_FOLLOWED, one request only, and the Location is nowhere.</summary>
    /// <param name="status">The redirect status the target answers.</param>
    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task SameHostRedirect_NotFollowed(int status)
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, async (context, seen) =>
        {
            context.Response.StatusCode = status;
            context.Response.RedirectLocation = $"http://localhost:{context.Request.Url!.Port}{RedirectMarker}";
            await Task.CompletedTask;
        }, broker);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);

        var testId = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "REDIRECT_NOT_FOLLOWED", status.ToString(System.Globalization.CultureInfo.InvariantCulture), "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.Single(rig.Server.Requests);
        Assert.DoesNotContain(RedirectMarker, await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>W12 (QA-A04, every redirect status 301, 302, 303, 307, 308): a redirect to ANOTHER host is not followed and the second server saw nothing at all (no request, so no credential).</summary>
    /// <param name="status">The redirect status the target answers.</param>
    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task OtherHostRedirect_NotFollowed_SecondServerSawNothing(int status)
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var second = LoopbackServer.Json("{\"leaked\":true}");
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, async (context, seen) =>
        {
            context.Response.StatusCode = status;
            context.Response.RedirectLocation = second.Origin + RedirectMarker;
            await Task.CompletedTask;
        }, broker);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);

        var testId = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        Assert.Equal("REDIRECT_NOT_FOLLOWED", (await ResultAsync(testId)).Code);
        Assert.Empty(second.Requests);
        Assert.DoesNotContain(RedirectMarker, await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>
    /// WA-F02: an ACTIVE revision on an unbound scope gets NO credential for a TEST REQUEST or a SAMPLE REQUEST: no lease, the upstream sees no key and answers its own 401, the row says NoAllowedHosts
    /// and the refused delivery is audited NoListNotPermitted. (A reachability probe of the same revision still uses the credential: the test above.)
    /// </summary>
    /// <param name="kind">TestRequest or SampleRequest.</param>
    [Theory]
    [InlineData("TestRequest")]
    [InlineData("SampleRequest")]
    public async Task ActiveOnUnboundScope_TestOrSampleRequest_RunsUnauthenticated(string kind)
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);

        var testId = await RunTestAsync(rig, rig.RevisionId, new ConnectionTestSpec(kind, "GET", "/vendors"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "HTTP_STATUS", "401", "NoAllowedHosts"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.False(Assert.Single(rig.Server.Requests).Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(await LeasesAsync(testId));
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("runner.connector.secret-delivered|Error|NoListNotPermitted|null|Refused|", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("broker.probe", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>WA-F02: once the scope is BOUND and the host listed, an ACTIVE revision's test request IS sent with the credential (the list decides, not the legacy rule).</summary>
    [Fact]
    public async Task ActiveOnListedHost_TestRequest_UsesTheCredential()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "localhost", rig.Server.Port);

        var testId = await RunTestAsync(rig, rig.RevisionId, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "200", "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
    }

    /// <summary>
    /// WA-F05: the Runner repeats the Platform API's path rule INCLUDING the credential parameter name: a row whose path carries the manifest's query credential parameter (a name no secret rule
    /// would flag on its own) is CONNECT_FAILED with nothing sent and no lease, even on a listed host.
    /// </summary>
    [Fact]
    public async Task PathWithTheCredentialParameter_SendsNothing()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, QueryAuth);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);
        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        var testId = Guid.NewGuid();
        await RowsAsync(
            "INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy, Kind, RequestMethod, RequestPath, Status, ClaimedAt, ClaimedBy) VALUES (@I, @T, @C, @R, @U, N'TestRequest', N'GET', N'/vendors?zq=1', N'Running', SYSUTCDATETIME(), N'test')",
            ("@I", testId), ("@T", rig.World.TenantId), ("@C", rig.ConnectionId), ("@R", draft), ("@U", rig.Checker));

        await worker.CompleteAsync(new ConnectionTestWorker.Claim(testId, rig.World.TenantId, rig.ConnectionId, draft, "TestRequest", "GET", "/vendors?zq=1"), default);

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "CONNECT_FAILED"), (result.Status, result.Code));
        Assert.Empty(await LeasesAsync(testId));
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W12: a test whose path no longer validates (the Runner checks again), whose method is not GET or HEAD, or that leaves the base URL, is CONNECT_FAILED with nothing sent and no lease.</summary>
    [Fact]
    public async Task InvalidRowContent_SendsNothing()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);
        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();

        foreach (var (kind, method, path) in new[] { ("TestRequest", "GET", "/a/../b"), ("TestRequest", "GET", "//other.example/x"), ("TestRequest", "GET", "/x?token=abc"), ("TestRequest", "GET", null) })
        {
            var testId = Guid.NewGuid();
            await RowsAsync(
                "INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy, Kind, RequestMethod, RequestPath, Status, ClaimedAt, ClaimedBy) VALUES (@I, @T, @C, @R, @U, @K, @M, @P, N'Running', SYSUTCDATETIME(), N'test')",
                ("@I", testId), ("@T", rig.World.TenantId), ("@C", rig.ConnectionId), ("@R", draft), ("@U", rig.Checker), ("@K", kind), ("@M", method), ("@P", (object?)path ?? DBNull.Value));
            await worker.CompleteAsync(new ConnectionTestWorker.Claim(testId, rig.World.TenantId, rig.ConnectionId, draft, kind, method, path), default);

            var result = await ResultAsync(testId);
            Assert.Equal(("Completed", "CONNECT_FAILED"), (result.Status, result.Code));
            Assert.Null(result.Path);
            Assert.Empty(await LeasesAsync(testId));
            await RowsAsync("UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE TestId = @I AND Status IN (N'Pending', N'Running')", ("@I", testId));
        }

        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W12: the key, the Location value, the vault path and every token are in no row, audit record or log line, for an allowed test and a refused one.</summary>
    [Fact]
    public async Task NothingSecretInRowLogsOrAudit()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);

        var allowed = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));
        await RowsAsync("UPDATE connectors.ConnectionTests SET RequestedAt = DATEADD(MINUTE, -20, RequestedAt) WHERE ConnectionId = @C", ("@C", rig.ConnectionId));
        await RowsAsync("DELETE FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T", ("@T", rig.World.TenantId));
        await BindAsync(rig, "other.example.test", 443);
        var refused = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        foreach (var testId in new[] { allowed, refused })
        {
            var everything = await EverythingAsync(rig, testId);
            Assert.DoesNotContain(Key, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretServingBrokerProcess.SecretName(world.TenantId, "HttpApi", "invoke"), everything, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("credentials/" + world.TenantId.ToString("D"), everything, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bearer ", everything, StringComparison.Ordinal);
        }
    }

    /// <summary>W14: every attempt is audited, allowed and refused alike, with reason codes and without the secret, token, vault path or key id.</summary>
    [Fact]
    public async Task EveryAttempt_IsAudited()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "localhost", rig.Server.Port);
        var draft = await NewDraftAsync(rig);

        var allowed = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));
        await RowsAsync("DELETE FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T AND HostPattern = N'localhost'", ("@T", rig.World.TenantId));
        await RowsAsync("UPDATE connectors.ConnectionTests SET RequestedAt = DATEADD(MINUTE, -20, RequestedAt) WHERE ConnectionId = @C", ("@C", rig.ConnectionId));
        // The binding stays after the last entry is removed: the same host is now refused by a BOUND scope with no entries.
        var refused = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        var allowedAudit = string.Join("\n", await TestAuditAsync(allowed));
        var refusedAudit = string.Join("\n", await TestAuditAsync(refused));
        Assert.Contains("broker.probe.granted|Granted|null|Draft|Listed|", allowedAudit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|Listed|", allowedAudit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Error|HostNotListed|null|Refused|", refusedAudit, StringComparison.Ordinal);
        Assert.Equal("HostNotAllowed", (await ResultAsync(refused)).Mode);
        Assert.Empty(await LeasesAsync(refused));

        var everything = allowedAudit + refusedAudit + string.Join("\n", await RowsAsync("SELECT Attributes, ScopeName, TargetSystem, VaultProvider FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.connectionTestId') IN (@A, @B)", ("@A", allowed.ToString("D")), ("@B", refused.ToString("D"))));
        Assert.DoesNotContain(Key, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("credentials/" + world.TenantId.ToString("D"), everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("kid", everything, StringComparison.OrdinalIgnoreCase);
    }
}
