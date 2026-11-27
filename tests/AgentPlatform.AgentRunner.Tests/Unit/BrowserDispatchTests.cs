// File: BrowserDispatchTests.cs
// build-browser-engine review 1 (B3): the Runner's browser dispatch above the engine. PinnedToolBinding.InvokeAsync and DefinitionToolRuntime.RunBrowserAsync are driven with a fake
// IBrowserToolRuntime and no database or browser: the outcome mapping (Succeeded / Refused / Transient / TargetRejected), the Retryable flag (taken from the engine's outcome, never
// re-derived from the text of a code), and the ids passed through unchanged from the run context and the pinned tool version.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Reflection;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Tests of the Runner-side browser dispatch with a fake engine runtime.</summary>
public sealed class BrowserDispatchTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid DefinitionVersionId = Guid.NewGuid();
    private static readonly Guid ConnectionId = Guid.NewGuid();
    private static readonly Guid ToolVersionId = Guid.NewGuid();

    /// <summary>A fake engine runtime that records the call and answers with a fixed outcome.</summary>
    private sealed class FakeBrowserRuntime : IBrowserToolRuntime
    {
        /// <summary>Creates the fake with the outcome it answers.</summary>
        /// <param name="outcome">The outcome to return.</param>
        public FakeBrowserRuntime(BrowserToolOutcome outcome) => Outcome = outcome;

        /// <summary>The outcome returned.</summary>
        public BrowserToolOutcome Outcome { get; }

        /// <summary>Every call received.</summary>
        public List<BrowserToolCall> Calls { get; } = new();

        /// <inheritdoc/>
        public Task<BrowserToolOutcome> RunAsync(BrowserToolCall call, CancellationToken cancellationToken)
        {
            Calls.Add(call);
            return Task.FromResult(Outcome);
        }
    }

    /// <summary>Builds a pinned browser tool (BrowserAutomation, click) with the pinned connection columns.</summary>
    /// <returns>The tool version.</returns>
    private static ToolVersionDefinition BrowserTool() => new(
        ToolVersionId, Guid.NewGuid(), null, "click_pay", "d", 1, DefinitionStatus.Published,
        "BrowserAutomation", "{}", "{\"type\":\"object\"}", ToolSideEffect.Write,
        "Browser", "portal-login", Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        ConnectorOperationKey: "click", OperationStatus: "Available", ConnectorHasAvailableOperation: true,
        ConnectorDefinitionVersionId: DefinitionVersionId, ConnectionId: ConnectionId, DefinitionOperationKey: "click", MaxRecordsPerCall: 7, FixedParametersJson: "{\"a\":1}");

    /// <summary>Builds the binding over the browser tool with the fake runtime behind a real DefinitionToolRuntime.</summary>
    /// <param name="fake">The fake engine runtime.</param>
    /// <returns>The binding.</returns>
    private static PinnedToolBinding Build(FakeBrowserRuntime fake)
    {
        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, AllowAllLinkGate.Instance, NullLogger<DefinitionToolRuntime>.Instance, browser: fake);
        return new PinnedToolBinding(new[] { new PinnedTool(BrowserTool()) }, "node-7", new RecordingConnectorRegistry(), new RecordingSessionProvider(), NullLogger.Instance, new DefinitionRunContext(TenantId, runtime, null));
    }

    /// <summary>Invokes the tool once.</summary>
    /// <param name="binding">The binding.</param>
    /// <param name="runId">The run id.</param>
    /// <returns>The invocation result.</returns>
    private static Task<ToolInvocationResult> InvokeAsync(PinnedToolBinding binding, Guid runId) =>
        binding.InvokeAsync(new ToolInvocationRequest(runId, "call-1", "click_pay", "{\"target\":{\"strictSelector\":\"#pay\"}}"), CancellationToken.None);

    /// <summary>An ok outcome is Succeeded with ErrorKind.None and the result text unchanged.</summary>
    [Fact]
    public async Task OkOutcome_IsSucceededWithNoErrorKind()
    {
        var fake = new FakeBrowserRuntime(new BrowserToolOutcome("{\"x\":1,\"untrusted\":true}", null, null, false));

        var result = await InvokeAsync(Build(fake), Guid.NewGuid());

        Assert.True(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.None, result.ErrorKind);
        Assert.Equal("{\"x\":1,\"untrusted\":true}", result.ResultJson);
    }

    /// <summary>BROWSER_BUSY (the engine's only retryable outcome) is Transient.</summary>
    [Fact]
    public async Task BusyOutcome_IsTransient()
    {
        var fake = new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.Busy));
        Assert.True(fake.Outcome.Retryable);

        var result = await InvokeAsync(Build(fake), Guid.NewGuid());

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Transient, result.ErrorKind);
        Assert.Contains(BrowserErrorCodes.Busy, result.ResultJson, StringComparison.Ordinal);
    }

    /// <summary>The codes of every public constant of BrowserErrorCodes except BROWSER_BUSY and the platform faults (which have their own mapping).</summary>
    /// <returns>One row per code.</returns>
    public static IEnumerable<object[]> NonBusyCodes() =>
        typeof(BrowserErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)
            .Where(c => c != BrowserErrorCodes.Busy && c != BrowserErrorCodes.SessionLost && c != BrowserErrorCodes.LoginNotInVault && !BrowserErrorCodes.IsPlatformFault(c)).Select(c => new object[] { c }); // LOGIN_NOT_IN_VAULT is the link refusal (proven below)

    /// <summary>The platform-fault codes (no browser could be provided).</summary>
    /// <returns>One row per code.</returns>
    public static IEnumerable<object[]> PlatformFaultCodes() =>
        typeof(BrowserErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)
            .Where(BrowserErrorCodes.IsPlatformFault).Select(c => new object[] { c });

    /// <summary>A platform fault (refused or failed) maps to ErrorKind.PlatformFault so the Harness ends the agent step; the call is still failed and carries its code. The engine-not-available refusal of this host is a fault too.</summary>
    /// <param name="code">The code.</param>
    [Theory]
    [MemberData(nameof(PlatformFaultCodes))]
    public async Task PlatformFaultCode_IsMappedToPlatformFault(string code)
    {
        foreach (var outcome in new[] { BrowserToolOutcome.Fail(code), BrowserToolOutcome.Refuse(code) })
        {
            var result = await InvokeAsync(Build(new FakeBrowserRuntime(outcome)), Guid.NewGuid());

            Assert.False(result.Succeeded);
            Assert.Equal(ToolInvocationErrorKind.PlatformFault, result.ErrorKind);
            Assert.Contains(code, result.ResultJson, StringComparison.Ordinal);
        }
    }

    /// <summary>A browser that died under a live session (a failed SessionLost) is a platform fault; a call that found no session (a refused SessionLost) goes back to the model as a plain rejection.</summary>
    [Fact]
    public async Task SessionLost_DeadBrowserIsAFault_NoSuchSessionStaysWithTheModel()
    {
        var died = await InvokeAsync(Build(new FakeBrowserRuntime(BrowserToolOutcome.Fail(BrowserErrorCodes.SessionLost))), Guid.NewGuid());
        var noSession = await InvokeAsync(Build(new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.SessionLost))), Guid.NewGuid());

        Assert.Equal(ToolInvocationErrorKind.PlatformFault, died.ErrorKind);
        Assert.NotEqual(ToolInvocationErrorKind.PlatformFault, noSession.ErrorKind);
        Assert.False(noSession.Succeeded);
        Assert.Contains(BrowserErrorCodes.SessionLost, noSession.ResultJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// build-project-connections R3-B5: a browser secure-text lease the Broker refused because the login is not in the vault (LOGIN_NOT_IN_VAULT) is the LINK refusal: the step fails (LinkRefused, never retried,
    /// never handed to the model as a normal rejection) with the plain message; without a readable link login the message still asks the vault team to store it and names no entry.
    /// </summary>
    [Fact]
    public async Task LoginNotInVault_IsTheLinkRefusal_NotAModelRejection()
    {
        var refused = await InvokeAsync(Build(new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.LoginNotInVault))), Guid.NewGuid());

        Assert.False(refused.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.LinkRefused, refused.ErrorKind);
        Assert.Contains("LOGIN_NOT_IN_VAULT", refused.ResultJson, StringComparison.Ordinal);
        Assert.Contains("is not in the vault yet. Ask your vault team to store it.", refused.ResultJson, StringComparison.Ordinal);
        Assert.DoesNotContain("credentials/", refused.ResultJson, StringComparison.Ordinal);
    }

    /// <summary>A real capacity limit (BROWSER_BUSY) stays Transient and goes back to the model; the memory floor is a platform fault, not BROWSER_BUSY.</summary>
    [Fact]
    public async Task BusyStaysWithTheModel_LowMemoryIsAFault()
    {
        Assert.Equal(ToolInvocationErrorKind.Transient, (await InvokeAsync(Build(new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.Busy))), Guid.NewGuid())).ErrorKind);
        Assert.NotEqual(BrowserErrorCodes.Busy, BrowserErrorCodes.LowMemory);
        Assert.Equal(ToolInvocationErrorKind.PlatformFault, (await InvokeAsync(Build(new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.LowMemory))), Guid.NewGuid())).ErrorKind);
    }

    /// <summary>Any other code (a failure) is not Transient: it is TargetRejected, so it is never retried.</summary>
    /// <param name="code">The code.</param>
    [Theory]
    [MemberData(nameof(NonBusyCodes))]
    public async Task EveryOtherCode_FailedIsNotTransient(string code)
    {
        var fake = new FakeBrowserRuntime(BrowserToolOutcome.Fail(code));
        Assert.False(fake.Outcome.Retryable);

        var result = await InvokeAsync(Build(fake), Guid.NewGuid());

        Assert.False(result.Succeeded);
        Assert.NotEqual(ToolInvocationErrorKind.Transient, result.ErrorKind);
        Assert.Equal(ToolInvocationErrorKind.TargetRejected, result.ErrorKind);
        Assert.Contains(code, result.ResultJson, StringComparison.Ordinal);
    }

    /// <summary>Any other code as a refusal (nothing was performed) is Refused and never Transient.</summary>
    /// <param name="code">The code.</param>
    [Theory]
    [MemberData(nameof(NonBusyCodes))]
    public async Task EveryOtherCode_RefusedIsRefused(string code)
    {
        var fake = new FakeBrowserRuntime(BrowserToolOutcome.Refuse(code));

        var result = await InvokeAsync(Build(fake), Guid.NewGuid());

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
    }

    /// <summary>The Retryable flag of the engine's outcome decides, not the text of the code: a retryable outcome with another code is Transient; BROWSER_BUSY marked not retryable is not.</summary>
    [Fact]
    public async Task RetryableFlagDecides_NotTheCodeText()
    {
        var retryableOther = new FakeBrowserRuntime(new BrowserToolOutcome(null, "SOME_OTHER_CODE", "m", true, Retryable: true));
        var busyNotRetryable = new FakeBrowserRuntime(new BrowserToolOutcome(null, BrowserErrorCodes.Busy, "m", true, Retryable: false));

        Assert.Equal(ToolInvocationErrorKind.Transient, (await InvokeAsync(Build(retryableOther), Guid.NewGuid())).ErrorKind);
        Assert.Equal(ToolInvocationErrorKind.Refused, (await InvokeAsync(Build(busyNotRetryable), Guid.NewGuid())).ErrorKind);
    }

    /// <summary>The engine's Retryable flag and the code catalogue agree for every code (BROWSER_BUSY only).</summary>
    [Fact]
    public void RetryableFlagAgreesWithTheCodeCatalogue()
    {
        foreach (var args in NonBusyCodes())
        {
            var code = (string)args[0];
            Assert.False(BrowserToolOutcome.Refuse(code).Retryable);
            Assert.False(BrowserToolOutcome.Fail(code).Retryable);
        }

        Assert.True(BrowserToolOutcome.Refuse(BrowserErrorCodes.Busy).Retryable);
        Assert.True(BrowserToolOutcome.Fail(BrowserErrorCodes.Busy).Retryable);
    }

    /// <summary>Tenant, run and node come from the run context; definition version, connection, operation, credential pair, fixed parameters and record cap from the pinned tool; arguments pass through as text.</summary>
    [Fact]
    public async Task IdsAreTakenFromTheRunAndThePinnedTool()
    {
        var fake = new FakeBrowserRuntime(new BrowserToolOutcome("{}", null, null, false));
        var runId = Guid.NewGuid();

        await InvokeAsync(Build(fake), runId);

        var call = Assert.Single(fake.Calls);
        Assert.Equal(TenantId, call.TenantId);
        Assert.Equal(runId, call.RunId);
        Assert.Equal("node-7", call.NodeId);
        Assert.Equal(ToolVersionId, call.ToolVersionId);
        Assert.Equal("click", call.OperationKey);
        Assert.Equal(DefinitionVersionId, call.DefinitionVersionId);
        Assert.Equal(ConnectionId, call.ConnectionId);
        Assert.Equal("Browser", call.ToolCredentialTargetType);
        Assert.Equal("portal-login", call.ToolCredentialScopeName);
        Assert.Equal("{\"a\":1}", call.FixedParametersJson);
        Assert.Equal(7, call.ToolMaxRecordsPerCall);
        Assert.Equal("{\"target\":{\"strictSelector\":\"#pay\"}}", call.ArgumentsJson);
    }

    /// <summary>A host that composes no engine runtime answers ENGINE_NOT_AVAILABLE and runs nothing; that is a platform fault (revision cycle 2), so the agent step fails.</summary>
    [Fact]
    public async Task NoEngineRuntime_RefusesEngineNotAvailable()
    {
        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, AllowAllLinkGate.Instance, NullLogger<DefinitionToolRuntime>.Instance);
        var binding = new PinnedToolBinding(new[] { new PinnedTool(BrowserTool()) }, "node-7", new RecordingConnectorRegistry(), new RecordingSessionProvider(), NullLogger.Instance, new DefinitionRunContext(TenantId, runtime, null));

        var result = await InvokeAsync(binding, Guid.NewGuid());

        Assert.Equal(ToolInvocationErrorKind.PlatformFault, result.ErrorKind);
        Assert.Contains(DefinitionToolRuntime.EngineNotAvailable, result.ResultJson, StringComparison.Ordinal);
    }
}
