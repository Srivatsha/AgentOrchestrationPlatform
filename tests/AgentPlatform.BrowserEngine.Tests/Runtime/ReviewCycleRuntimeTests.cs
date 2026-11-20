// File: ReviewCycleRuntimeTests.cs
// build-browser-engine review 1, runtime level (the REAL BrowserToolRuntime, session service and registry over a fake engine, no browser):
//   B2   a session is bound to the connection revision it was opened from: once another revision is active the next step closes it (reason connectionChanged) and is refused
//        CONNECTION_CHANGED, non-retryable; a new open closes older-revision sessions of the same connection;
//   S10  the browser.session.closed record names the project of the session's binding;
//   S12  the page host is checked through the secure-text host gate BEFORE the credential is leased: a refusal never leases;
//   S21  the trace artifact id of a step reaches the step output as traceRef.

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Runtime;

/// <summary>Revision binding, close audit, pre-lease host check and traceRef at the runtime level.</summary>
public sealed class ReviewCycleRuntimeTests
{
    private const string Scope = "portal-login";
    private const string FixedSecure = "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\",\"field\":\"password\"}}";
    private const string Target = "{\"strictSelector\":\"#pw\"}";

    /// <summary>Builds a harness whose connection pins the Browser target type and the test scope, with a shared Credential asset pointing at that pair.</summary>
    private static RuntimeHarness Harness()
    {
        var h = new RuntimeHarness();
        h.Catalog.TargetType = "Browser";
        h.Catalog.Scope = Scope;
        h.Assets.Add(h.Catalog.TenantId, Guid.Empty, "Portal login", "Browser", Scope);
        return h;
    }

    /// <summary>B2: after a new revision is activated the next step is refused CONNECTION_CHANGED (not retryable), the session is closed and gone, the close is audited with reason connectionChanged, and a later call is SESSION_LOST.</summary>
    [Fact]
    public async Task NewRevisionClosesTheSessionAndRefusesTheStep()
    {
        var h = new RuntimeHarness();
        var handle = await h.OpenAsync();
        var step = "{\"sessionId\":\"" + handle + "\"}";
        Assert.True((await h.Runtime.RunAsync(h.Call("get_page_url", step), CancellationToken.None)).IsOk);
        var commandsBefore = h.Fake.Sessions[0].Commands.Count;

        h.Catalog.RevisionId = Guid.NewGuid(); // another revision of the same connection becomes active
        var after = await h.Runtime.RunAsync(h.Call("get_page_url", step), CancellationToken.None);

        Assert.False(after.IsOk);
        Assert.True(after.Refused);
        Assert.Equal(BrowserErrorCodes.ConnectionChanged, after.ErrorCode);
        Assert.False(after.Retryable);
        Assert.Equal(commandsBefore, h.Fake.Sessions[0].Commands.Count); // nothing reached the browser
        Assert.Equal(0, h.Registry.Count);
        Assert.True(h.Fake.Sessions[0].Closed);
        Assert.Contains(h.Audit.ClosedRecords, r => r.Reason == "connectionChanged");
        var next = await h.Runtime.RunAsync(h.Call("get_page_url", step), CancellationToken.None);
        Assert.Equal(BrowserErrorCodes.SessionLost, next.ErrorCode);
    }

    /// <summary>B2: opening a browser for the same connection under a new revision closes the older session instead of leaving two sessions in one context.</summary>
    [Fact]
    public async Task OpenUnderANewRevisionClosesTheOlderSession()
    {
        var h = new RuntimeHarness();
        await h.OpenAsync();
        h.Catalog.RevisionId = Guid.NewGuid();

        await h.OpenAsync();

        Assert.True(h.Fake.Sessions[0].Closed);
        Assert.False(h.Fake.Sessions[1].Closed);
        Assert.Equal(1, h.Registry.Count);
        Assert.Contains(h.Audit.ClosedRecords, r => r.Reason == "connectionChanged");
    }

    /// <summary>S10: the close record carries the project of the session's binding (the run's project), and the tenant and run.</summary>
    [Fact]
    public async Task ClosedRecordNamesTheProject()
    {
        var h = new RuntimeHarness();
        var handle = await h.OpenAsync();

        await h.Sessions.CloseAsync(handle, "explicit");

        var closed = Assert.Single(h.Audit.ClosedRecords);
        Assert.Equal(h.Attribution.ProjectId, closed.ProjectId);
        Assert.Equal(h.Catalog.TenantId, closed.TenantId);
        Assert.Equal(h.DefaultRun, closed.RunId);
        Assert.Equal("explicit", closed.Reason);
    }

    /// <summary>S12: a session on a page whose host the gate does not allow (another host, about:blank) is refused before the credential is leased: nothing leased, nothing delivered, one refusal audited.</summary>
    /// <param name="currentUrl">The page the session is on.</param>
    [Theory]
    [InlineData("http://other.test:7801/login")]
    [InlineData("about:blank")]
    [InlineData("http://127.0.0.1:7801/login")]
    public async Task DisallowedPageHostIsRefusedBeforeTheLease(string currentUrl)
    {
        var h = Harness();
        await h.OpenAsync();
        h.Fake.Sessions[0].CurrentUrl = currentUrl;
        var commandsBefore = h.Fake.Sessions[0].Commands.Count;

        var outcome = await h.Runtime.RunAsync(h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure), CancellationToken.None);

        Assert.True(outcome.Refused);
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, outcome.ErrorCode);
        Assert.Equal(0, h.Leaser.Leased);
        Assert.Equal(0, h.Leaser.Revoked);
        Assert.Empty(h.DeliveryAudit.Records);
        Assert.Equal(commandsBefore, h.Fake.Sessions[0].Commands.Count);
        Assert.Contains(h.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextHostNotAllowed, StringComparison.Ordinal));
    }

    /// <summary>S12 (control): a session on the start host passes the pre-check and the credential is leased and revoked.</summary>
    [Fact]
    public async Task AllowedPageHostLeasesTheCredential()
    {
        var h = Harness();
        await h.OpenAsync();
        h.Fake.Sessions[0].CurrentUrl = "http://allowed.test:7801/login";

        var outcome = await h.Runtime.RunAsync(h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure), CancellationToken.None);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        Assert.Equal((1, 1), (h.Leaser.Leased, h.Leaser.Revoked));
    }

    /// <summary>S21: when the engine reports a stored trace on a secure step the output carries it as traceRef (and nothing else of the engine's data beyond the evidence fields).</summary>
    [Fact]
    public async Task TraceIdReachesTheStepOutput()
    {
        var h = Harness();
        var traceId = Guid.NewGuid().ToString("D");
        h.Fake.Handler = command => command is SecureTypeCommand
            ? BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["traceRef"] = traceId, ["somethingElse"] = "page text" })
            : BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" });
        await h.OpenAsync();

        var outcome = await h.Runtime.RunAsync(h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure), CancellationToken.None);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        var result = JsonNode.Parse(outcome.ResultJson!)!.AsObject();
        Assert.Equal(traceId, result["traceRef"]!.GetValue<string>());
        Assert.Null(result["somethingElse"]);
    }
}
