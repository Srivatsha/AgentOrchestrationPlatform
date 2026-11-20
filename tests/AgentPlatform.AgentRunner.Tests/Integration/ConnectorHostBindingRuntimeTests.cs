// File: ConnectorHostBindingRuntimeTests.cs
// Control W10 of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.2): at RUN time a credential is delivered only to a host on its scope's
// allowed-hosts list. The REAL Runner container (real manifest validator, HTTP engine, host policy over the real list tables, and, where a lease matters, the REAL session provider
// and a REAL Credential Broker process), a loopback upstream, and a published definition-backed tool:
//   * CredentialNeverReachesUnlistedHost   a bound scope whose list does not name the connection's host: the call is refused BEFORE any lease is requested (no lease row, no Broker
//                                          event), nothing is sent, and the upstream saw no credential; the withheld credential is audited with its reason code.
//   * LegacyUnbound_Active_Delivers_WithHostPolicyAudit   a scope with no list keeps today's behaviour for an ACTIVE revision, and both the Broker's grant and the Runner's delivery
//                                          are audited with hostPolicy NoListLegacyAllow (the Broker also records the connection the lease was for).
//   * ListedHost_Active_Delivers            a listed host receives the credential; the audit says Listed.
//   * PagingNextLink_NeverCarriesCredentialElsewhere   a next link to another origin never gets a request (the second server saw nothing), and the host decision is asked AGAIN for
//                                          every page: a list that stops allowing the host between pages stops the call before the second request is sent.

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

    private static async Task<DefinitionRig> RigAsync(AgentInvokeTestSupport.World world, Func<HttpListenerContext, SeenRequest, Task> upstream, SecretServingBrokerProcess broker)
    {
        var rig = await DefinitionRig.CreateAsync(
            upstream, scope: "invoke", auth: HeaderAuth, useRealSessions: true, basePath: "/api/v1", listPath: "/items", existingWorld: world, replace: RunnerAudit(),
            configure: new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress, ["AgentToolkit:AllowedHosts:1"] = "127.0.0.1" });
        // The Broker's run lease also needs the run's workflow version to DECLARE the scope (promotion does this for a real workflow).
        await RowsAsync("INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'HttpApi', N'invoke' FROM execution.RunHistory WHERE RunId = @R;", ("@R", rig.RunId));
        return rig;
    }

    /// <summary>W10: a bound scope whose list does not name the connection's host refuses the call before any lease: no lease, no request sent, no Broker event, and the withheld credential is audited.</summary>
    [Fact]
    public async Task CredentialNeverReachesUnlistedHost()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "other.example.test", 443);

        var outcome = await rig.CallAsync();

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Refused);
        Assert.Equal(DefinitionRunCodes.CredentialHostNotAllowed, outcome.ErrorCode);
        Assert.Empty(rig.Server.Requests);
        Assert.Equal("0|", Assert.Single(await RowsAsync("SELECT COUNT(*) FROM security.CredentialLeases WHERE RunId = @R", ("@R", rig.RunId))));
        var audit = string.Join("\n", await RunAuditAsync(rig.RunId));
        Assert.Contains("runner.connector.secret-delivered|Error|HostNotListed|Refused|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("broker.lease", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, audit + string.Join("\n", rig.Logs.Lines), StringComparison.Ordinal);
    }

    /// <summary>W10: an ACTIVE revision on a scope with no list delivers as before; the Broker's grant (with the connection) and the Runner's delivery both say NoListLegacyAllow.</summary>
    [Fact]
    public async Task LegacyUnbound_Active_Delivers_WithHostPolicyAudit()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        var audit = string.Join("\n", await RunAuditAsync(rig.RunId));
        Assert.Contains("broker.lease.granted|Granted|null|NoListLegacyAllow|null|" + rig.ConnectionId.ToString("D"), audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|NoListLegacyAllow|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, audit + string.Join("\n", rig.Logs.Lines), StringComparison.Ordinal);
    }

    /// <summary>W10: a host on the bound list receives the credential and both audit records say Listed.</summary>
    [Fact]
    public async Task ListedHost_Active_Delivers()
    {
        var world = await AgentInvokeTestSupport.CreateWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", "invoke", JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await RigAsync(world, RequiresKey(Key), broker);
        await BindAsync(rig, "localhost", rig.Server.Port);

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        var audit = string.Join("\n", await RunAuditAsync(rig.RunId));
        Assert.Contains("broker.lease.granted|Granted|null|Listed|null|" + rig.ConnectionId.ToString("D"), audit, StringComparison.Ordinal);
        Assert.Contains("runner.connector.secret-delivered|Granted|null|Listed|localhost:" + rig.Server.Port, audit, StringComparison.Ordinal);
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
            return Task.FromResult(Asked <= _allowFirst ? CredentialHostDecision.Allowed(Guid.NewGuid()) : CredentialHostDecision.Refuse(CredentialHostRefusal.HostNotListed));
        }
    }

    private static HttpEngineRequest PagedRequest(string origin, ConnectorCredential credential, CredentialHostGuard? guard)
    {
        var operation = new ManifestOperation("list", "List", "Items", "Lists items.", "GET", "/items", "/items", Array.Empty<ManifestParameter>(), null, new ManifestPaging("link", null, null), null, null);
        return new HttpEngineRequest(origin + "/v1", operation, new Dictionary<string, string>(), origin + "/v1/items", 1000, 10, 8 * 1024 * 1024, null, "tenant-scope", credential, guard);
    }

    private static ConnectorCredential HeaderCredential() =>
        ConnectorCredential.Create(new ManifestAuth("apiKey", "header", "X-Api-Key", null), new Dictionary<string, string> { ["apiKey"] = Key }).Credential!;

    /// <summary>W10: a next link to another origin never gets a request (the second server saw nothing); and the host decision is asked for EVERY page, so a list that stops allowing the host stops the call before the second request.</summary>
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
        var crossOrigin = await engine.ExecuteAsync(PagedRequest(pointing.Origin, HeaderCredential(), new CredentialHostGuard(new CountingPolicy(int.MaxValue), world.TenantId, "HttpApi", "invoke", CredentialRevisionState.Active, CredentialHostPurpose.RunCall)), default);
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
        var stopped = await engine.ExecuteAsync(PagedRequest(paged.Origin, HeaderCredential(), new CredentialHostGuard(policy, world.TenantId, "HttpApi", "invoke", CredentialRevisionState.Active, CredentialHostPurpose.RunCall)), default);
        Assert.Equal(DefinitionRunCodes.CredentialHostNotAllowed, stopped.ErrorCode);
        Assert.Equal(2, policy.Asked);
        Assert.Equal(new[] { "localhost:" + paged.Port, "localhost:" + paged.Port }, policy.Hosts);
        Assert.Single(paged.Requests); // page two was never sent
    }
}
