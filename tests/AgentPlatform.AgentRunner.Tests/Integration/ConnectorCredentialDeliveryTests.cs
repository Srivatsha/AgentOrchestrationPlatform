// File: ConnectorCredentialDeliveryTests.cs
// Runtime secret delivery on the HttpApi definition path (build-connector-credentials part 2), over the REAL definition runtime, real SQL stores, real HTTP
// engine against a real loopback server and the REAL shared audit table. The only double is the session provider: it hands out a lease with a known secret,
// records the requested lifetime and every close, and can deny, fail to revoke or carry no value; the real Broker round trip is proven in
// ConnectorCredentialLabEndToEndTests. Claims proven here:
//   * the secret reaches the wire on the manifest's placement (header, query, Basic, Bearer) and nowhere else;
//   * an upstream that ECHOES the secret (in the body or in an error) leaves no trace of it in the step output, the stored artifact, logs or telemetry;
//   * one short lease per step, revoked at step end on success, failure, cancel and a failing revoke (which never fails the step);
//   * database-login, no scope and no secret are refused before anything is sent; a denied lease sends nothing;
//   * the delivery is audited (required: a failed audit write stops delivery) with run, node, scope and lease id and no value;
//   * N1: a fixed parameter on the credential's own name is refused when the tool is defined.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ICredentialSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ICredentialSessionHandle;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>A session provider that hands out a lease carrying a known secret and records what the runtime does with it.</summary>
internal sealed class LeasingSessionProvider : ISessionProvider
{
    private readonly ConcurrentQueue<SessionRequest> _opens = new();
    private int _closes;

    /// <summary>The secret fields the lease delivers (null delivers no value).</summary>
    public IReadOnlyDictionary<string, string>? Fields { get; set; }

    /// <summary>When true, opening throws the Broker's denial exception.</summary>
    public bool Deny { get; set; }

    /// <summary>When true, closing throws (a revoke that failed).</summary>
    public bool ThrowOnClose { get; set; }

    /// <summary>The lease id every session carries.</summary>
    public Guid LeaseId { get; } = Guid.NewGuid();

    /// <summary>Every session request received.</summary>
    public IReadOnlyList<SessionRequest> Opens => _opens.ToArray();

    /// <summary>The number of sessions closed (leases revoked).</summary>
    public int CloseCount => Volatile.Read(ref _closes);

    /// <inheritdoc/>
    public string TargetType => "HttpApi";

    /// <inheritdoc/>
    public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct)
    {
        _opens.Enqueue(request);
        if (Deny)
        {
            throw new CredentialCheckoutDeniedException("denied by the test");
        }

        return Task.FromResult<IRuntimeSessionHandle>(new Handle(request.RunId, request.TargetType, LeaseId, Fields is null ? null : new LeasedSecret(Fields)));
    }

    /// <inheritdoc/>
    public Task CloseAsync(IRuntimeSessionHandle handle)
    {
        Interlocked.Increment(ref _closes);
        return ThrowOnClose ? throw new HttpRequestException("revoke failed") : Task.CompletedTask;
    }

    private sealed class Handle : IRuntimeSessionHandle, ICredentialSessionHandle
    {
        public Handle(RunId runId, string targetType, Guid leaseId, LeasedSecret? secret)
        {
            RunId = runId;
            TargetType = targetType;
            LeaseId = leaseId;
            LeasedSecret = secret;
        }

        public SessionId Id { get; } = SessionId.NewSessionId();

        public RunId RunId { get; }

        public string TargetType { get; }

        public DateTimeOffset CredentialExpiresAt { get; } = DateTimeOffset.UtcNow.AddMinutes(5);

        public bool IsOpen => true;

        public Guid LeaseId { get; }

        public LeasedSecret? LeasedSecret { get; }

        public Task<string> ExecuteCommandAsync(string command, CancellationToken ct) => Task.FromResult(string.Empty);
    }
}

/// <summary>An audit helper whose write always fails (proves "no record, no delivery").</summary>
internal sealed class FailingDeliveryAudit : IConnectorSecretDeliveryAudit
{
    /// <summary>The number of times a write was attempted.</summary>
    public int Attempts { get; private set; }

    /// <inheritdoc/>
    public Task RecordAsync(ConnectorSecretDelivery delivery, bool required, CancellationToken cancellationToken = default)
    {
        Attempts++;
        return required ? throw new InvalidOperationException("audit store down") : Task.CompletedTask;
    }
}

/// <summary>Secret delivery on the definition path.</summary>
public sealed class ConnectorCredentialDeliveryTests
{
    private const string Key = "sk-live-9f3a77c1d2e44b0a";

    private static readonly Dictionary<string, string> KeyFields = new() { ["apiKey"] = Key };

    private static readonly object HeaderAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };

    private static Task Json(HttpListenerContext c, string body, int status = 200) => LoopbackServer.WriteAsync(c, status, "application/json", body);

    /// <summary>Registers the real shared audit and the Runner's delivery helper, then the given session provider, in the rig's container.</summary>
    private static Action<IServiceCollection> Compose(LeasingSessionProvider sessions, Action<IServiceCollection>? more = null) => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
        services.AddSingleton<ISessionProvider>(sessions);
        more?.Invoke(services);
    };

    private static Task<DefinitionRig> RigAsync(Func<HttpListenerContext, SeenRequest, Task> handler, object auth, LeasingSessionProvider sessions, string? scope = "invoke", Action<IServiceCollection>? more = null, string? fixedParametersJson = null) =>
        DefinitionRig.CreateAsync(handler, scope: scope, auth: auth, replace: Compose(sessions, more), fixedParametersJson: fixedParametersJson);

    private static async Task<List<Dictionary<string, object?>>> AuditRowsAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM audit.AuditEvents WHERE RunId = @r AND EventType = 'runner.connector.secret-delivered' ORDER BY Sequence", connection);
        command.Parameters.AddWithValue("@r", runId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string AllText(IEnumerable<Dictionary<string, object?>> rows) => string.Join("|", rows.SelectMany(r => r.Values).Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Collects every tag value of every activity started while the listener lives (telemetry).</summary>
    private sealed class TagCapture : IDisposable
    {
        private readonly ActivityListener _listener;
        private readonly ConcurrentQueue<string> _values = new();

        public TagCapture()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    _values.Enqueue(activity.DisplayName);
                    foreach (var tag in activity.TagObjects)
                    {
                        _values.Enqueue(tag.Key + "=" + tag.Value);
                    }

                    foreach (var baggage in activity.Baggage)
                    {
                        _values.Enqueue(baggage.Key + "=" + baggage.Value);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public string Text => string.Join("\n", _values);

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>Header placement: the key is on the wire as X-Api-Key and only there; the lease is short, revoked once, and audited with run, node, scope and lease id.</summary>
    [Fact]
    public async Task ApiKeyHeader_IsDelivered_TheLeaseIsShortAndRevoked_AndTheDeliveryIsAudited()
    {
        var sessions = new LeasingSessionProvider { Fields = KeyFields };
        await using var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(2)), HeaderAuth, sessions);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        var seen = Assert.Single(rig.Server.Requests);
        Assert.Equal(Key, seen.Headers["X-Api-Key"]);
        Assert.DoesNotContain(Key, seen.PathAndQuery, StringComparison.Ordinal);
        var open = Assert.Single(sessions.Opens);
        Assert.Equal(("HttpApi", "invoke"), (open.TargetType, open.ScopeName));
        Assert.Equal(TimeSpan.FromSeconds(60), open.RequestedCredentialTtl);
        Assert.Equal(1, sessions.CloseCount);

        var row = Assert.Single(await AuditRowsAsync(rig.RunId));
        Assert.Equal(("Granted", "node1", "invoke", rig.World.TenantId), ((string?)row["Outcome"], (string?)row["NodeId"], (string?)row["ScopeName"], (Guid)row["TenantId"]));
        Assert.Equal(sessions.LeaseId, (Guid)row["LeaseId"]!);
        Assert.Equal("http-api", row["TargetSystem"]);
        Assert.Contains("\"placement\":\"header\"", (string)row["Attributes"]!, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, AllText(new[] { row }), StringComparison.Ordinal);
        Assert.DoesNotContain(Key, outcome.ResultJson!, StringComparison.Ordinal);
    }

    /// <summary>Query placement: the key is a query parameter on the wire only; the URL the engine checks and logs, the logs and the output never hold it.</summary>
    [Fact]
    public async Task ApiKeyQuery_IsOnTheWireOnly()
    {
        var sessions = new LeasingSessionProvider { Fields = KeyFields };
        var auth = new { type = "apiKey", placement = new { @in = "query", name = "api-key" } };
        await using var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), auth, sessions);

        var outcome = await rig.CallAsync("{\"q\":\"x\"}");

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        var seen = Assert.Single(rig.Server.Requests);
        Assert.Equal("/v1/items?q=x&api-key=" + Key, seen.PathAndQuery);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal));
        Assert.DoesNotContain(Key, outcome.ResultJson!, StringComparison.Ordinal);
    }

    /// <summary>Basic and Bearer placements set the Authorization header from the leased fields.</summary>
    [Fact]
    public async Task BasicAndBearer_SetTheAuthorizationHeader()
    {
        var basicSessions = new LeasingSessionProvider { Fields = new Dictionary<string, string> { ["username"] = "svc-reader", ["password"] = "pw-0123456789" } };
        await using (var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), new { type = "basic" }, basicSessions))
        {
            Assert.True((await rig.CallAsync()).IsOk);
            var header = Assert.Single(rig.Server.Requests).Headers["Authorization"];
            Assert.Equal("Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("svc-reader:pw-0123456789")), header);
        }

        var bearerSessions = new LeasingSessionProvider { Fields = new Dictionary<string, string> { ["token"] = Key } };
        await using (var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), new { type = "bearer" }, bearerSessions))
        {
            Assert.True((await rig.CallAsync()).IsOk);
            Assert.Equal("Bearer " + Key, Assert.Single(rig.Server.Requests).Headers["Authorization"]);
        }
    }

    /// <summary>An upstream that echoes the key in the body (inline and artifact results) and in an error leaves no trace in the output, the stored artifact, logs, telemetry or audit.</summary>
    [Fact]
    public async Task AnEchoedSecret_LeavesNoTraceAnywhere()
    {
        using var telemetry = new TagCapture();
        var sessions = new LeasingSessionProvider { Fields = KeyFields };
        var mode = "inline";
        await using var rig = await RigAsync(async (c, seen) =>
        {
            var echoed = seen.Headers["X-Api-Key"];
            switch (mode)
            {
                case "inline":
                    await Json(c, "{\"items\":[{\"id\":1,\"echo\":\"" + echoed + "\",\"headers\":\"X-Api-Key: " + echoed + "\"}]}");
                    break;
                case "artifact":
                    await Json(c, "{\"items\":[" + string.Join(',', Enumerable.Range(0, 120).Select(i => "{\"id\":" + i + ",\"echo\":\"" + echoed + "\"}")) + "]}");
                    break;
                default:
                    await Json(c, "{\"error\":\"bad request, header X-Api-Key was " + echoed + "\"}", 500);
                    break;
            }
        }, HeaderAuth, sessions);

        var inline = await rig.CallAsync();
        Assert.True(inline.IsOk, inline.ErrorMessage);
        Assert.DoesNotContain(Key, inline.ResultJson!, StringComparison.Ordinal);
        Assert.Contains("[redacted]", inline.ResultJson!, StringComparison.Ordinal);

        mode = "artifact";
        var large = await rig.CallAsync();
        Assert.True(large.IsOk, large.ErrorMessage);
        var artifactId = JsonDocument.Parse(large.ResultJson!).RootElement.GetProperty("artifactId").GetGuid();
        Assert.DoesNotContain(Key, large.ResultJson!, StringComparison.Ordinal);
        var reader = rig.Provider.GetRequiredService<AgentPlatform.Artifacts.Application.Interfaces.IArtifactContentReader>();
        var read = new ReadArtifactTool(reader, rig.Provider.GetRequiredService<IRunAttributionReader>(), rig.Provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ConnectorCredentialDeliveryTests>>(), 200);
        var page = await read.ReadAsync(rig.World.TenantId, rig.RunId, "{\"artifactId\":\"" + artifactId + "\",\"offset\":0,\"limit\":50}", default);
        Assert.True(page.Succeeded, page.Json);
        Assert.DoesNotContain(Key, page.Json, StringComparison.Ordinal);
        Assert.Contains("[redacted]", page.Json, StringComparison.Ordinal);

        mode = "error";
        var failed = await rig.CallAsync();
        Assert.False(failed.IsOk);
        Assert.DoesNotContain(Key, (failed.ErrorMessage ?? string.Empty) + failed.ErrorCode + failed.ResultJson, StringComparison.Ordinal);

        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal));
        Assert.DoesNotContain(Key, telemetry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, AllText(await AuditRowsAsync(rig.RunId)), StringComparison.Ordinal);
        Assert.Equal(3, sessions.CloseCount);
    }

    /// <summary>The lease is revoked when the call is cancelled mid-flight, and a revoke that fails never fails the step.</summary>
    [Fact]
    public async Task TheLease_IsRevokedOnCancel_AndARevokeFailureNeverFailsTheStep()
    {
        var sessions = new LeasingSessionProvider { Fields = KeyFields };
        await using var slow = await RigAsync(async (c, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            await Json(c, DefinitionRig.Items(1));
        }, HeaderAuth, sessions);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.Runtime.RunAsync(new DefinitionToolCall(slow.World.TenantId, slow.RunId, "node1", slow.Tool, "{}"), cancel.Token));
        Assert.Equal(1, sessions.CloseCount);

        var failing = new LeasingSessionProvider { Fields = KeyFields, ThrowOnClose = true };
        await using var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), HeaderAuth, failing);
        var outcome = await rig.CallAsync();
        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        Assert.Equal(1, failing.CloseCount);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal));
    }

    /// <summary>database-login is refused by the HTTP engine before any lease or socket, with a generic error and an audited Error event.</summary>
    [Fact]
    public async Task DatabaseLogin_IsRefused_AndAudited()
    {
        var sessions = new LeasingSessionProvider { Fields = new Dictionary<string, string> { ["username"] = "dbuser-reader", ["password"] = "db-password-0123" } };
        await using var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), new { type = "databaseLogin", placement = new { @in = "database-login" } }, sessions);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.Refused);
        Assert.Equal("PLACEMENT_NOT_SUPPORTED", outcome.ErrorCode);
        Assert.Contains("not supported by this engine", outcome.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(sessions.Opens);
        var row = Assert.Single(await AuditRowsAsync(rig.RunId));
        Assert.Equal(("Error", "PlacementUnsupported"), ((string?)row["Outcome"], (string?)row["ReasonCode"]));
        Assert.Null(row["LeaseId"]);
        Assert.DoesNotContain("db-password-0123", AllText(new[] { row }), StringComparison.Ordinal);
    }

    /// <summary>A denied lease sends nothing and is audited; no scope or no delivered value are refused; a tool without a scope on an unauthenticated connector never leases.</summary>
    [Fact]
    public async Task DeniedLease_NoScope_AndNoSecret_SendNothing()
    {
        var denied = new LeasingSessionProvider { Fields = KeyFields, Deny = true };
        await using (var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), HeaderAuth, denied))
        {
            var outcome = await rig.CallAsync();
            Assert.Equal("credential_unavailable", outcome.ErrorCode);
            Assert.Empty(rig.Server.Requests);
            var row = Assert.Single(await AuditRowsAsync(rig.RunId));
            Assert.Equal(("Error", "LeaseDenied"), ((string?)row["Outcome"], (string?)row["ReasonCode"]));
        }

        var noValue = new LeasingSessionProvider { Fields = null };
        await using (var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), HeaderAuth, noValue))
        {
            Assert.Equal("credential_unavailable", (await rig.CallAsync()).ErrorCode);
            Assert.Empty(rig.Server.Requests);
            Assert.Equal(1, noValue.CloseCount);
            Assert.Equal("NoSecretDelivered", (string?)Assert.Single(await AuditRowsAsync(rig.RunId))["ReasonCode"]);
        }

        var unused = new LeasingSessionProvider { Fields = KeyFields };
        await using (var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), HeaderAuth, unused, scope: null))
        {
            var outcome = await rig.CallAsync();
            Assert.True(outcome.Refused);
            Assert.Equal(DefinitionToolRuntime.CredentialScopeRequired, outcome.ErrorCode);
            Assert.Empty(rig.Server.Requests);
            Assert.Empty(unused.Opens);
        }

        await using (var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), new { type = "none" }, unused, scope: null))
        {
            Assert.True((await rig.CallAsync()).IsOk);
            Assert.Empty(unused.Opens);
            Assert.DoesNotContain("X-Api-Key", Assert.Single(rig.Server.Requests).Headers.Keys, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The delivery audit is required: when it cannot be written nothing is sent, and the lease is revoked.</summary>
    [Fact]
    public async Task AFailedAuditWrite_StopsTheDelivery_AndRevokesTheLease()
    {
        var sessions = new LeasingSessionProvider { Fields = KeyFields };
        var audit = new FailingDeliveryAudit();
        await using var rig = await RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), HeaderAuth, sessions, more: s => s.AddSingleton<IConnectorSecretDeliveryAudit>(audit));

        var outcome = await rig.CallAsync();

        Assert.Equal(DefinitionToolRuntime.CredentialAuditFailed, outcome.ErrorCode);
        Assert.Empty(rig.Server.Requests);
        Assert.Equal(1, audit.Attempts);
        Assert.Equal(1, sessions.CloseCount);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal));
    }

    /// <summary>N1: a fixed parameter on the credential's own name is refused (case-insensitively) when the tool is defined.</summary>
    [Fact]
    public async Task N1_AFixedParameterOnTheCredentialsName_IsRefusedAtDefinition()
    {
        var sessions = new LeasingSessionProvider { Fields = KeyFields };
        // A header name that is not itself secret-shaped, so the refusal shown is the N1 rule and not the general no-secrets rule that also catches "X-Api-Key".
        var auth = new { type = "apiKey", placement = new { @in = "header", name = "X-Lab-Ref" } };
        foreach (var name in new[] { "X-Lab-Ref", "x-lab-ref", "X-LAB-REF" })
        {
            var ex = await Assert.ThrowsAsync<AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException>(
                () => RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), auth, sessions, fixedParametersJson: "{\"" + name + "\":\"some-value-123\"}"));
            Assert.Equal("FIXED_PARAMETERS_INVALID", ex.Code);
            Assert.Contains("credential", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("some-value-123", ex.Message, StringComparison.Ordinal);
        }

        // The secret-shaped spelling is refused too (by whichever rule sees it first).
        await Assert.ThrowsAsync<AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException>(
            () => RigAsync((c, _) => Json(c, DefinitionRig.Items(1)), HeaderAuth, sessions, fixedParametersJson: "{\"x-api-key\":\"some-value-123\"}"));
    }
}
