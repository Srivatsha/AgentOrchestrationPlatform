// File: ConnectorHostBindingRuntimeTests.cs
// Control W10 under the binding rule (owner decision 2026-11-20, build-destination-simplification; supersedes the allowed-hosts design of connection-wizard.md 5.2): at RUN time a
// credential is delivered only to the destination of the connection revision a second person approved. The REAL Runner container (real manifest validator, HTTP engine, binding policy
// over the real revision rows, and, where a lease matters, the REAL session provider and a REAL Credential Broker process), a loopback upstream (the rig runs as Development, the only
// environment where loopback is allowed), and a published definition-backed tool:
//   * ActiveRevision_OwnDestination_Delivers_AndBothAuditsSayBound   the Active revision's own destination receives the credential; the Broker's grant (with the connection) and the
//                                          Runner's delivery are both audited with hostPolicy Bound. No list, no setting.
//   * SharedScope_EachConnectionGetsItsOwnDestinationOnly   a second Active connection of the tenant uses the same scope with another destination: the rig's call still delivers to
//                                          its own destination, and the real policy refuses the rig's revision for the other connection's destination (DestinationMismatch).
//   * CredentialNeverReachesAnotherDestination   a credentialed engine call guarded by the rig's revision but aimed at another server is refused before any socket (the other server
//                                          saw nothing).
//   * PagingNextLink_NeverCarriesCredentialElsewhere   a next link to another origin never gets a request (the second server saw nothing), and the host decision is asked AGAIN for
//                                          every page: a decision that stops allowing the host between pages stops the call before the second request is sent.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.Integration.HostBindingSupport;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Run-time host binding of credentials on the definition path.</summary>
public sealed class ConnectorHostBindingRuntimeTests
{
    private const string Key = "runtime-key-8e13b5d0c9a7";

    private static readonly object HeaderAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };

    private static Func<HttpListenerContext, SeenRequest, Task> RequiresKey(string expected) => (context, seen) =>
    {
        var supplied = seen.Headers.TryGetValue("X-Api-Key", out var value) ? value : string.Empty;
        var ok = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        return ok
            ? LoopbackServer.WriteAsync(context, 200, "application/json", DefinitionRig.Items(2))
            : LoopbackServer.WriteAsync(context, 401, "application/problem+json", "{\"title\":\"Unauthorized\"}");
    };

    private static Action<IServiceCollection> RunnerAudit() => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
    };

    /// <summary>Builds the rig over a real Broker process, with the Runner's platform audit, and declares the scope on the run's workflow version.</summary>
    /// <param name="world">The tenant world.</param>
    /// <param name="upstream">The upstream handler.</param>
    /// <param name="broker">The real Broker process.</param>
    /// <returns>The rig.</returns>
    private static async Task<DefinitionRig> RigAsync(AgentInvokeTestSupport.World world, Func<HttpListenerContext, SeenRequest, Task> upstream, SecretServingBrokerProcess broker)
    {
        var rig = await DefinitionRig.CreateAsync(
            upstream, scope: "invoke", auth: HeaderAuth, useRealSessions: true, basePath: "/api/v1", listPath: "/items", existingWorld: world, replace: RunnerAudit(),
            configure: new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress });
        // The Broker's run lease also needs the run's workflow version to DECLARE the scope (promotion does this for a real workflow).
        await RowsAsync("INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'HttpApi', @S FROM execution.RunHistory WHERE RunId = @R;", ("@R", rig.RunId), ("@S", world.Scope("invoke")));
        return rig;
    }

    /// <summary>Adds a second connection of the rig's tenant and definition with an Active revision on the same scope and another destination.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="baseUrl">The other connection's base URL.</param>
    private static async Task AddOtherConnectionAsync(DefinitionRig rig, string baseUrl)
    {
        var connectionId = Guid.NewGuid();
        await RowsAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", rig.World.TenantId), ("@D", rig.DefinitionId), ("@N", FixedTestData.UniqueName("other")), ("@U", rig.World.Author.UserId));
        await DefinitionRig.InsertActiveRevisionAsync(rig.World, connectionId, Guid.NewGuid(), 1, baseUrl, "HttpApi", rig.World.Scope("invoke"), 100, previousRevisionId: null);
    }

    /// <summary>W10: the Active revision's own destination receives the credential; the Broker's grant (with the connection) and the Runner's delivery both say Bound.</summary>
    [Fact]
    public async Task ActiveRevision_OwnDestination_Delivers_AndBothAuditsSayBound()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        var audit = string.Join("\n", await RunAuditAsync(rig.RunId));
        Assert.Contains("broker.lease.granted|Granted|null|Bound|null|" + rig.ConnectionId.ToString("D"), audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|Bound|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, audit + string.Join("\n", rig.Logs.Lines), StringComparison.Ordinal);
    }

    /// <summary>Deliverable 1 (shared scope): another Active connection uses the same scope with another destination; the rig's call delivers to its own destination only, and the real
    /// policy refuses the rig's revision for the other connection's destination.</summary>
    [Fact]
    public async Task SharedScope_EachConnectionGetsItsOwnDestinationOnly()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await AddOtherConnectionAsync(rig, "https://other.example.test/api/v1");

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        var policy = rig.Provider.GetRequiredService<ICredentialHostPolicy>();
        var elsewhere = await policy.EvaluateAsync(
            new CredentialHostQuery(world.TenantId, "HttpApi", world.Scope("invoke"), CredentialHostNormalizer.FromUrl(new Uri("https://other.example.test/api/v1")).Value!, CredentialRevisionState.Active, CredentialHostPurpose.RunCall, rig.RevisionId),
            default);
        Assert.False(elsewhere.MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, elsewhere.Refusal);
    }

    /// <summary>W10: a credentialed engine call guarded by the rig's revision (the real binding policy) but aimed at another server is refused before any socket; that server saw nothing.</summary>
    [Fact]
    public async Task CredentialNeverReachesAnotherDestination()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var other = LoopbackServer.Json("{\"items\":[]}");
        await using var rig = await DefinitionRig.CreateAsync((context, seen) => LoopbackServer.WriteAsync(context, 200, "application/json", DefinitionRig.Items(1)), scope: "invoke", auth: HeaderAuth, existingWorld: world);
        var engine = rig.Provider.GetRequiredService<IHttpDefinitionEngine>();
        var guard = new CredentialHostGuard(rig.Provider.GetRequiredService<ICredentialHostPolicy>(), world.TenantId, "HttpApi", world.Scope("invoke"), CredentialRevisionState.Active, CredentialHostPurpose.RunCall, rig.RevisionId);

        var refused = await engine.ExecuteAsync(PagedRequest(other.Origin, HeaderCredential(), guard), default);

        Assert.Equal(DefinitionRunCodes.CredentialHostNotAllowed, refused.ErrorCode);
        Assert.Empty(other.Requests);
    }

    private sealed class CountingPolicy : ICredentialHostPolicy
    {
        private readonly int _allowFirst;

        public CountingPolicy(int allowFirst) => _allowFirst = allowFirst;

        public int Asked { get; private set; }

        public List<string> Hosts { get; } = new();

        public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
        {
            Asked++;
            Hosts.Add(query.Host.Display);
            return Task.FromResult(Asked <= _allowFirst ? CredentialHostDecision.Allowed : CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch));
        }
    }

    private static HttpEngineRequest PagedRequest(string origin, ConnectorCredential credential, CredentialHostGuard? guard)
    {
        var operation = new ManifestOperation("list", "List", "Items", "Lists items.", "GET", "/items", "/items", Array.Empty<ManifestParameter>(), null, new ManifestPaging("link", null, null), null, null);
        return new HttpEngineRequest(origin + "/v1", operation, new Dictionary<string, string>(), origin + "/v1/items", 1000, 10, 8 * 1024 * 1024, null, "tenant-scope", credential, guard);
    }

    private static ConnectorCredential HeaderCredential() =>
        ConnectorCredential.Create(new ManifestAuth("apiKey", "header", "X-Api-Key", null), new Dictionary<string, string> { ["apiKey"] = Key }).Credential!;

    /// <summary>W10: a next link to another origin never gets a request (the second server saw nothing); and the host decision is asked for EVERY page, so a decision that stops allowing the host stops the call before the second request.</summary>
    [Fact]
    public async Task PagingNextLink_NeverCarriesCredentialElsewhere()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var second = LoopbackServer.Json("{\"items\":[]}");
        await using var rig = await DefinitionRig.CreateAsync((context, seen) => LoopbackServer.WriteAsync(context, 200, "application/json", DefinitionRig.Items(1)), scope: null, existingWorld: world);
        var engine = rig.Provider.GetRequiredService<IHttpDefinitionEngine>();

        // (a) the upstream points the next page at another origin: PAGING_ORIGIN_MISMATCH, and the other server is never contacted.
        await using var pointing = LoopbackServer.Start((context, seen) =>
        {
            context.Response.Headers["Link"] = $"<{second.Origin}/v1/items?page=2>; rel=\"next\"";
            return LoopbackServer.WriteAsync(context, 200, "application/json", DefinitionRig.Items(1));
        });
        var crossOrigin = await engine.ExecuteAsync(PagedRequest(pointing.Origin, HeaderCredential(), new CredentialHostGuard(new CountingPolicy(int.MaxValue), world.TenantId, "HttpApi", world.Scope("invoke"), CredentialRevisionState.Active, CredentialHostPurpose.RunCall)), default);
        Assert.Equal(DefinitionRunCodes.PagingOriginMismatch, crossOrigin.ErrorCode);
        Assert.Empty(second.Requests);
        Assert.Equal(Key, Assert.Single(pointing.Requests).Headers["X-Api-Key"]);

        // (b) same-origin pages: the policy is asked for page one and again for page two; refusing the second stops the call before page two is sent.
        await using var paged = LoopbackServer.Start((context, seen) =>
        {
            context.Response.Headers["Link"] = $"<http://localhost:{context.Request.Url!.Port}/v1/items?page=2>; rel=\"next\"";
            return LoopbackServer.WriteAsync(context, 200, "application/json", DefinitionRig.Items(1));
        });
        var policy = new CountingPolicy(allowFirst: 1);
        var stopped = await engine.ExecuteAsync(PagedRequest(paged.Origin, HeaderCredential(), new CredentialHostGuard(policy, world.TenantId, "HttpApi", world.Scope("invoke"), CredentialRevisionState.Active, CredentialHostPurpose.RunCall)), default);
        Assert.Equal(DefinitionRunCodes.CredentialHostNotAllowed, stopped.ErrorCode);
        Assert.Equal(2, policy.Asked);
        Assert.Equal(new[] { "localhost:" + paged.Port, "localhost:" + paged.Port }, policy.Hosts);
        Assert.Single(paged.Requests); // page two was never sent
    }
}
