// File: ConnectionProbeCredentialTests.cs
// The credentialed Test connection (build-connector-credentials part 2, item 7): the probe applies a leased credential with the same placement code a real
// call uses, and its answer stays generic. Three outcomes over a real loopback server and the real probe: OK (the target accepted the credential),
// HTTP_STATUS 401 or 403 (the target rejected it: "unauthorised") and CONNECT_FAILED (unreachable). Whatever the target sends back (body, headers, an echo of
// the key) and the credential itself never appear in the result, which is a code, a status number and the elapsed time. The result type has no member that
// could hold them. NOTE: the Runner's test worker does not lease yet; the Broker's lease needs a run and a connection test has none (see the hand-back).
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

using System.Net;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The credentialed probe's three generic outcomes.</summary>
public sealed class ConnectionProbeCredentialTests
{
    private const string Key = "probe-key-7f21c9d0b3a8";

    private static ConnectorCredential Credential(ManifestAuth auth, string value = Key) =>
        ConnectorCredential.Create(auth, new Dictionary<string, string> { ["apiKey"] = value, ["token"] = value }).Credential!;

    private static readonly ManifestAuth HeaderAuth = new("apiKey", "header", "X-Api-Key", null);

    private static Task Gate(HttpListenerContext c, SeenRequest seen)
    {
        // A target that reflects the key in its error body and headers, to prove the probe keeps none of it.
        var supplied = seen.Headers.TryGetValue("X-Api-Key", out var v) ? v : string.Empty;
        c.Response.Headers["X-Echo"] = supplied;
        return supplied == Key
            ? LoopbackServer.WriteAsync(c, 200, "application/json", "{\"ok\":true}")
            : LoopbackServer.WriteAsync(c, supplied.Length == 0 ? 401 : 403, "application/json", "{\"error\":\"rejected key " + supplied + "\"}");
    }

    /// <summary>The right credential gives OK, an absent or a wrong one gives the target's 401 or 403 as HTTP_STATUS, and no result member holds the key or the target's text.</summary>
    [Fact]
    public async Task TheCredential_IsAppliedToTheProbe_AndTheAnswerIsGeneric()
    {
        await using var rig = await DefinitionRig.CreateAsync(Gate);
        var probe = rig.Provider.GetRequiredService<ConnectionProbe>();
        var baseUrl = rig.Server.Origin + "/v1";

        var accepted = await probe.ProbeAsync(baseUrl, default, Credential(HeaderAuth));
        var anonymous = await probe.ProbeAsync(baseUrl, default);
        var wrong = await probe.ProbeAsync(baseUrl, default, Credential(HeaderAuth, "wrong-key-000000000"));

        Assert.Equal(("OK", 200), (accepted.ResultCode, accepted.HttpStatus));
        Assert.Equal(("HTTP_STATUS", 401), (anonymous.ResultCode, anonymous.HttpStatus));
        Assert.Equal(("HTTP_STATUS", 403), (wrong.ResultCode, wrong.HttpStatus));
        foreach (var result in new[] { accepted, anonymous, wrong })
        {
            Assert.DoesNotContain(Key, result.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("wrong-key", result.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("rejected", result.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(Key, rig.Server.Requests.First().Headers["X-Api-Key"]);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal) || line.Contains("wrong-key", StringComparison.Ordinal));
    }

    /// <summary>A query-placed key and a Basic credential reach the target the same way a real call sends them.</summary>
    [Fact]
    public async Task QueryAndBasicPlacements_AreAppliedToo()
    {
        await using var rig = await DefinitionRig.CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"));
        var probe = rig.Provider.GetRequiredService<ConnectionProbe>();
        var baseUrl = rig.Server.Origin + "/v1";

        await probe.ProbeAsync(baseUrl, default, Credential(new ManifestAuth("apiKey", "query", "key", null)));
        await probe.ProbeAsync(baseUrl, default, ConnectorCredential.Create(new ManifestAuth("basic", null, null, null), new Dictionary<string, string> { ["username"] = "svc-reader", ["password"] = "pw-0123456789" }).Credential!);

        var seen = rig.Server.Requests;
        Assert.Equal("/v1?key=" + Key, seen[0].PathAndQuery);
        Assert.StartsWith("Basic ", seen[1].Headers["Authorization"], StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(Key, StringComparison.Ordinal) || line.Contains("pw-0123456789", StringComparison.Ordinal));
    }

    /// <summary>A target that cannot be reached is CONNECT_FAILED, never an exception text, and the credential is not in the answer.</summary>
    [Fact]
    public async Task AnUnreachableTarget_IsGeneric()
    {
        await using var rig = await DefinitionRig.CreateAsync(Gate);
        var probe = rig.Provider.GetRequiredService<ConnectionProbe>();
        var baseUrl = rig.Server.Origin + "/v1";
        await rig.Server.DisposeAsync();

        var result = await probe.ProbeAsync(baseUrl, default, Credential(HeaderAuth));

        Assert.Equal("CONNECT_FAILED", result.ResultCode);
        Assert.Null(result.HttpStatus);
        Assert.DoesNotContain(Key, result.ToString(), StringComparison.Ordinal);
    }
}
