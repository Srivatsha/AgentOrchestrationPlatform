// File: DraftCredentialedTestTests.cs
// Controls W12 and W14 (Runner and Broker part) of the connection wizard threat model, under the binding rule (owner decision 2026-11-20, Security Architect decision D1 of
// build-destination-simplification; supersedes the allowed-hosts design of connection-wizard.md 5.2): the credentialed test of a DRAFT connection revision, end to end with nothing
// between the Runner's ConnectionTestWorker and the vault seam doubled except the upstream:
//   * a real connection with a real Draft revision whose credential scope HttpApi/invoke belongs to a tenant of the real test database;
//   * the REAL worker, the REAL binding policy over the REAL revision and submission rows, a REAL Credential Broker process serving the key from the Development secret provider at the
//     tenant-bound path, and a loopback upstream that answers 200 only with the right X-Api-Key (the rig runs as Development, the only environment where loopback is allowed).
// Proven: a SUBMITTED Draft on a fresh (never approved) scope is tested WITH its credential at its own destination (Broker lease, delivery audit Bound, lease revoked, response preview is a
// type skeleton) and the row says CredentialMode Used; a Draft at EXACTLY a destination the scope is already approved for gets the credential submitted or not (Option 2, owner 2026-11-25:
// audit ApprovedDestination, with the Broker's `submitted` flag truthful); a Draft that was not submitted (or whose submission was withdrawn) at a destination not approved, or a Draft whose
// destination differs from the one an Active revision already binds the scope to, is tested WITHOUT the credential (no lease, the upstream sees no key, CredentialMode HostNotAllowed)
// and the refusal is audited with its code (NotSubmitted, ScopeBoundElsewhere);
// an Active revision uses the credential for every kind of test; EVERY redirect, same host included, is REDIRECT_NOT_FOLLOWED and the other server saw nothing; the request path is
// cleared when the row completes; and the key, the Location value, the vault path and the token are in no row, audit record or log line.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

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

/// <summary>The credentialed test of a Draft revision, through the real Broker, binding policy and worker.</summary>
[Collection("ConnectionTestWorkers")]
public sealed class DraftCredentialedTestTests
{
    private const string Key = "draft-key-5c2e91a40d7b";
    private const string RedirectMarker = "/redirect-target-marker-31ac";

    /// <summary>A credential scope no Active or Superseded revision of the rig uses: never approved, so only the earliest-claim rule (Bound) can allow a submitted Draft there.</summary>
    private const string FreshScope = "invoke-fresh";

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
        var configure = new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress };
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

    /// <summary>
    /// W12 (D1): a SUBMITTED Draft on a FRESH scope (never approved; its destination is not an approved one, so Option 2 does not apply) is tested WITH the credential at its own destination
    /// (it is the earliest claim): the upstream sees the key, the row says Used, a lease was issued and revoked, the preview is a skeleton, the path is cleared, and both audits say Bound.
    /// </summary>
    [Fact]
    public async Task SubmittedDraft_OwnDestination_SendsCredential()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope(FreshScope), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig, scopeName: world.Scope(FreshScope));
        await SubmitAsync(rig, draft);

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
        Assert.Contains("broker.probe.granted|Granted|null|Draft|Bound|", audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|Bound|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.Contains("broker.lease.revoked|Granted|", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER-VENDOR-NAME", await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>W12 (D1): a submitted Draft whose destination CHANGED (another server) while the Active revision binds the scope to the original one is tested WITHOUT the credential: no lease, the new destination sees no key and answers its own 401, the row says HostNotAllowed, the refusal is audited ScopeBoundElsewhere.</summary>
    [Fact]
    public async Task ChangedDestinationDraft_ScopeBoundElsewhere_NoCredential()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var other = LoopbackServer.Start(RequiresKey(Key));
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig, other.Origin + "/api/v1");
        await SubmitAsync(rig, draft);

        var testId = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "HTTP_STATUS", "401", "HostNotAllowed"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.False(Assert.Single(other.Requests).Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(await LeasesAsync(testId));
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("runner.connector.secret-delivered|Error|ScopeBoundElsewhere|null|Refused|localhost:" + other.Port, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("broker.probe", audit, StringComparison.Ordinal);
    }

    /// <summary>W12 (D1): a Draft that was NOT submitted for approval, at a destination the scope is NOT approved for (another server), is tested without the credential (HostNotAllowed, NotSubmitted), exactly as CC-F02 did for an unapproved revision.</summary>
    [Fact]
    public async Task UnsubmittedDraft_NoCredential()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var other = LoopbackServer.Start(RequiresKey(Key));
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig, other.Origin + "/api/v1");

        var testId = await RunTestAsync(rig, draft, ConnectionTestSpec.Reachability);

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "HTTP_STATUS", "401", "HostNotAllowed"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.False(Assert.Single(other.Requests).Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(await LeasesAsync(testId));
        Assert.Contains("runner.connector.secret-delivered|Error|NotSubmitted|null|Refused|", string.Join("\n", await TestAuditAsync(testId)), StringComparison.Ordinal);
    }

    /// <summary>
    /// Option 2 (owner, 2026-11-25): a Draft at EXACTLY the destination the scope's Active revision is approved for gets the credential for a probe whether or not it was submitted: the upstream
    /// sees the key, the row says Used, the lease is revoked, and both audits say ApprovedDestination; the Broker's grant records <c>submitted</c> true or false truthfully.
    /// </summary>
    /// <param name="submit">True to submit the Draft first.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftAtAnApprovedDestination_GetsTheCredential_AuditedApprovedDestination(bool submit)
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig);
        if (submit)
        {
            await SubmitAsync(rig, draft);
        }

        var testId = await RunTestAsync(rig, draft, ConnectionTestSpec.Reachability);

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "200", "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        Assert.NotEqual("null", Assert.Single(await LeasesAsync(testId)).Split('|')[6]); // revoked
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("broker.probe.granted|Granted|null|Draft|ApprovedDestination|", audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|ApprovedDestination|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.Equal(submit ? "true" : "false", await ProbeSubmittedFlagAsync(testId));
        Assert.DoesNotContain(Key, await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>W12: an ACTIVE revision uses the credential for its own destination and both the Broker's probe grant and the Runner's delivery say Bound.</summary>
    [Fact]
    public async Task ActiveRevision_UsesTheCredential_AndSaysBound()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);

        var testId = await RunTestAsync(rig, rig.RevisionId, ConnectionTestSpec.Reachability);

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "200", "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("broker.probe.granted|Granted|null|Active|Bound|", audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|Bound|", audit, StringComparison.Ordinal);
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
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, async (context, seen) =>
        {
            context.Response.StatusCode = status;
            context.Response.RedirectLocation = $"http://localhost:{context.Request.Url!.Port}{RedirectMarker}";
            await Task.CompletedTask;
        }, broker);
        var draft = await NewDraftAsync(rig);
        await SubmitAsync(rig, draft);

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
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var second = LoopbackServer.Json("{\"leaked\":true}");
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, async (context, seen) =>
        {
            context.Response.StatusCode = status;
            context.Response.RedirectLocation = second.Origin + RedirectMarker;
            await Task.CompletedTask;
        }, broker);
        var draft = await NewDraftAsync(rig);
        await SubmitAsync(rig, draft);

        var testId = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        Assert.Equal("REDIRECT_NOT_FOLLOWED", (await ResultAsync(testId)).Code);
        Assert.Empty(second.Requests);
        Assert.DoesNotContain(RedirectMarker, await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>
    /// WA-F02 under the binding rule: an ACTIVE revision's TEST REQUEST and SAMPLE REQUEST are sent with the credential to its own destination (the approved destination decides, for
    /// every kind alike; there is no list and no legacy rule any more).
    /// </summary>
    /// <param name="kind">TestRequest or SampleRequest.</param>
    [Theory]
    [InlineData("TestRequest")]
    [InlineData("SampleRequest")]
    public async Task ActiveRevision_TestOrSampleRequest_UsesTheCredential(string kind)
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);

        var testId = await RunTestAsync(rig, rig.RevisionId, new ConnectionTestSpec(kind, "GET", "/vendors"));

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "200", "Used"), (result.Status, result.Code, result.HttpStatus, result.Mode));
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        Assert.DoesNotContain(Key, await EverythingAsync(rig, testId), StringComparison.Ordinal);
    }

    /// <summary>
    /// WA-F05: the Runner repeats the Platform API's path rule INCLUDING the credential parameter name: a row whose path carries the manifest's query credential parameter (a name no secret rule
    /// would flag on its own) is CONNECT_FAILED with nothing sent and no lease, even for a submitted Draft.
    /// </summary>
    [Fact]
    public async Task PathWithTheCredentialParameter_SendsNothing()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker, QueryAuth);
        var draft = await NewDraftAsync(rig);
        await SubmitAsync(rig, draft);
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
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig);
        await SubmitAsync(rig, draft);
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
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope(FreshScope), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig, scopeName: world.Scope(FreshScope));
        await SubmitAsync(rig, draft);

        var allowed = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));
        await RowsAsync("UPDATE connectors.ConnectionTests SET RequestedAt = DATEADD(MINUTE, -20, RequestedAt) WHERE ConnectionId = @C", ("@C", rig.ConnectionId));
        await WithdrawAsync(rig, draft); // no open submission any more: refused (NotSubmitted)
        var refused = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        foreach (var testId in new[] { allowed, refused })
        {
            var everything = await EverythingAsync(rig, testId);
            Assert.DoesNotContain(Key, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretServingBrokerProcess.SecretName(world.TenantId, "HttpApi", world.Scope(FreshScope)), everything, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("credentials/" + world.TenantId.ToString("D"), everything, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bearer ", everything, StringComparison.Ordinal);
        }
    }

    /// <summary>W14: every attempt is audited, allowed and refused alike, with reason codes and without the secret, token, vault path or key id.</summary>
    [Fact]
    public async Task EveryAttempt_IsAudited()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope(FreshScope), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        var draft = await NewDraftAsync(rig, scopeName: world.Scope(FreshScope));
        await SubmitAsync(rig, draft);

        var allowed = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));
        await WithdrawAsync(rig, draft);
        await RowsAsync("UPDATE connectors.ConnectionTests SET RequestedAt = DATEADD(MINUTE, -20, RequestedAt) WHERE ConnectionId = @C", ("@C", rig.ConnectionId));
        // The submission was withdrawn: the same Draft and destination are now refused (NotSubmitted).
        var refused = await RunTestAsync(rig, draft, new ConnectionTestSpec("TestRequest", "GET", "/vendors"));

        var allowedAudit = string.Join("\n", await TestAuditAsync(allowed));
        var refusedAudit = string.Join("\n", await TestAuditAsync(refused));
        Assert.Contains("broker.probe.granted|Granted|null|Draft|Bound|", allowedAudit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|null|Bound|", allowedAudit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Error|NotSubmitted|null|Refused|", refusedAudit, StringComparison.Ordinal);
        Assert.Equal("HostNotAllowed", (await ResultAsync(refused)).Mode);
        Assert.Empty(await LeasesAsync(refused));

        var everything = allowedAudit + refusedAudit + string.Join("\n", await RowsAsync("SELECT Attributes, ScopeName, TargetSystem, VaultProvider FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.connectionTestId') IN (@A, @B)", ("@A", allowed.ToString("D")), ("@B", refused.ToString("D"))));
        Assert.DoesNotContain(Key, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("credentials/" + world.TenantId.ToString("D"), everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("kid", everything, StringComparison.OrdinalIgnoreCase);
    }
}
