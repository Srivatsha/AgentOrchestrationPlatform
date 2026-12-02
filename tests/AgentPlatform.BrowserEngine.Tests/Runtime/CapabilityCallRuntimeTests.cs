// File: CapabilityCallRuntimeTests.cs
// build-capabilities-17b (revision 1): the chain runtime -> engine -> audit for a CAPABILITY call, over the REAL BrowserToolRuntime and BrowserSessionService with a fake engine (no browser starts):
//   * the call's Capability key reaches every BrowserAuditContext the runtime builds (session opened, secure text asset resolved, lease granted, used, refused); a tool call carries none;
//   * a model argument that names a connection (or a tenant) is an undeclared key: the real binder refuses it INVALID_ARGUMENTS before any session is touched, so steering through arguments does nothing.
// The real Chromium proof of the same call shape is in Live/CapabilityActionLiveTests.

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Runtime;

/// <summary>A capability call through the real runtime: the capability reaches the audit; arguments cannot steer the connection.</summary>
public sealed class CapabilityCallRuntimeTests
{
    private const string Scope = "portal-login";
    private const string Asset = "Portal login";
    private const string FixedSecure = "{\"secureTextRef\":{\"credentialAsset\":\"" + Asset + "\",\"field\":\"password\"}}";
    private const string Target = "{\"strictSelector\":\"#pw\"}";

    /// <summary>A harness whose connection pins the Browser target type and scope, with a shared Credential asset for that pair, and an engine that audits before it types (as the real one does).</summary>
    private static RuntimeHarness Harness()
    {
        var h = new RuntimeHarness();
        h.Catalog.TargetType = "Browser";
        h.Catalog.Scope = Scope;
        h.Assets.Add(h.Catalog.TenantId, Guid.Empty, Asset, "Browser", Scope);
        h.Fake.Handler = command =>
        {
            if (command is SecureTypeCommand secure)
            {
                secure.Context.BeforeTypingAsync(new SecureTextFacts("allowed.test", secure.Field, 0), CancellationToken.None).GetAwaiter().GetResult();
                secure.Secret.Clear();
                return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true });
            }

            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" });
        };
        return h;
    }

    /// <summary>The call a capability action makes: no tool version (Guid.Empty) and the capability key.</summary>
    private static BrowserToolCall CapabilityCall(RuntimeHarness h, string operation, string arguments, string? fixedParameters = null) =>
        h.Call(operation, arguments, fixedParameters: fixedParameters) with { ToolVersionId = Guid.Empty, Capability = "browser" };

    /// <summary>The capability key reaches the audit context of the session open, the asset resolution, the lease and the secure use; a tool call (no capability) carries none.</summary>
    [Fact]
    public async Task TheCapabilityKey_ReachesEveryAuditContextOfTheCall_AndAToolCallCarriesNone()
    {
        var h = Harness();
        var toolRun = Guid.NewGuid();
        var opened = await h.Runtime.RunAsync(CapabilityCall(h, "open_browser", "{\"url\":\"http://allowed.test:7801/\"}"), default);
        Assert.True(opened.IsOk, opened.ErrorCode);

        var typed = await h.Runtime.RunAsync(CapabilityCall(h, "type_into", "{\"target\":" + Target + "}", FixedSecure), default);
        Assert.True(typed.IsOk, typed.ErrorCode);

        var capabilityEvents = h.Audit.Capabilities.Select(c => c.Event).ToArray();
        Assert.Equal(new[] { "opened", "secure_text.asset_resolved", "secure_text.lease_granted", "secure_text.used" }, capabilityEvents);
        Assert.All(h.Audit.Capabilities, c => Assert.Equal("browser", c.Capability));

        // a tool call (same runtime, another run) opens a session whose events carry no capability
        var tool = await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\"}", toolRun), default);
        Assert.True(tool.IsOk, tool.ErrorCode);
        Assert.Null(h.Audit.Capabilities.Last().Capability);
        Assert.Equal("opened", h.Audit.Capabilities.Last().Event);
    }

    /// <summary>A refused secure step of a capability call (the named asset is not reachable) is audited WITH the capability key.</summary>
    [Fact]
    public async Task ARefusedSecureStep_IsAuditedWithTheCapabilityKey()
    {
        var h = Harness();
        await h.Runtime.RunAsync(CapabilityCall(h, "open_browser", "{\"url\":\"http://allowed.test:7801/\"}"), default);

        var refused = await h.Runtime.RunAsync(CapabilityCall(h, "type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"No such asset\",\"field\":\"password\"}}"), default);

        Assert.True(refused.Refused);
        var row = Assert.Single(h.Audit.Capabilities, c => c.Event == "secure_text.refused");
        Assert.Equal("browser", row.Capability);
    }

    /// <summary>A model argument naming a connection or tenant is an undeclared key: the real binder refuses it before any session is touched, whatever the call's own pinned connection is.</summary>
    [Theory]
    [InlineData("connectionId")]
    [InlineData("tenantId")]
    [InlineData("definitionVersionId")]
    public async Task AnArgumentThatNamesAConnectionOrTenant_IsRefusedByTheBinder_BeforeAnySessionIsTouched(string key)
    {
        var h = Harness();
        await h.Runtime.RunAsync(CapabilityCall(h, "open_browser", "{\"url\":\"http://allowed.test:7801/\"}"), default);
        var commands = h.Fake.Sessions[0].Commands.Count;

        var outcome = await h.Runtime.RunAsync(CapabilityCall(h, "get_text", "{\"target\":" + Target + ",\"" + key + "\":\"" + Guid.NewGuid() + "\"}"), default);

        Assert.True(outcome.Refused);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, outcome.ErrorCode);
        Assert.Equal(commands, h.Fake.Sessions[0].Commands.Count);
        Assert.Equal(1, h.Fake.Launches);
    }
}
