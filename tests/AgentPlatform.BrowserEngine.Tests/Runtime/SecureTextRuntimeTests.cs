// File: SecureTextRuntimeTests.cs
// build-browser-engine part 2, runtime level (the REAL BrowserToolRuntime, session service, registry and binder over a fake engine, no browser): the controls that live in the runtime
// and its seams.
//   BE-C18  SecureTextArgumentTests.FixedScopeMustEqualToolScope / ModelCannotSupplySecureTextRef / OnlyTypeIntoResolvesSecureText (nothing leased)
//   BE-C21  the delivery audit and the secure-text audit are REQUIRED and written before the engine types; a failing audit means nothing typed; a refusal is audited
//   BE-C22  SecureTextLeaseTests.LeaseRevokedAtStepEnd on success, engine refusal, failure and cancellation; a failed lease is a refusal and nothing runs
//   BE-C23  the output of a secure step is {succeeded, untrusted} only
//   BE-C24  the marker secret appears in no outcome, audit record, delivery record, log line or stored artifact
//   BE-C43  uploads resolve only run artifacts (UPLOAD_NOT_FOUND for everything else); the audit callback runs before the files are set
//   BE-C44  BROWSER_BUSY (retryable, before launch) for the memory floor, BROWSER_RESOURCE_LIMIT (non-retryable) from a session
//   BE-C56  SessionOpenAuditFailureClosesSession (BROWSER_AUDIT_FAILED, nothing registered, browser closed)
//   BE-C32  evidence ids of a failure reach the model-safe message; settings come from the revision only

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Runtime;

/// <summary>Secure text, uploads, limits and audit at the runtime level.</summary>
public sealed class SecureTextRuntimeTests
{
    private const string Scope = "portal-login";
    private const string FixedSecure = "{\"secureTextRef\":{\"credentialScope\":\"" + Scope + "\",\"field\":\"password\"}}";
    private const string Target = "{\"strictSelector\":\"#pw\"}";

    /// <summary>Builds a runtime harness whose connection pins the Browser target type and the test scope, optionally with an engine handler and a free-memory figure.</summary>
    private static RuntimeHarness Harness(Func<BrowserCommand, BrowserCommandResult>? handler = null, long freeMemory = long.MaxValue)
    {
        var h = new RuntimeHarness(freeMemoryMegabytes: freeMemory);
        h.Catalog.TargetType = "Browser";
        h.Catalog.Scope = Scope;
        if (handler is not null)
        {
            h.Fake.Handler = handler;
        }

        return h;
    }

    /// <summary>Runs one call through the real runtime.</summary>
    private static Task<BrowserToolOutcome> RunAsync(RuntimeHarness h, BrowserToolCall call, CancellationToken ct = default) => h.Runtime.RunAsync(call, ct);

    /// <summary>A handler that behaves like the engine for a secure typing: it calls the required audit callback before it "types".</summary>
    private static Func<BrowserCommand, BrowserCommandResult> EngineLike(List<string> order, string? refuseWith = null) => command =>
    {
        if (command is SecureTypeCommand secure)
        {
            if (refuseWith is not null)
            {
                secure.Context.RefusedAsync(refuseWith, "allowed.test", CancellationToken.None).GetAwaiter().GetResult();
                secure.Secret.Clear();
                return BrowserCommandResult.Fail(refuseWith);
            }

            secure.Context.BeforeTypingAsync(new SecureTextFacts("allowed.test", secure.Field, 0), CancellationToken.None).GetAwaiter().GetResult();
            order.Add("typed");
            _ = secure.Secret.Reveal();
            secure.Secret.Clear();
            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true });
        }

        return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" });
    };

    /// <summary>BE-C18: the fixed scope must equal the tool version's pinned scope; a mismatch is refused and audited, nothing is leased, nothing runs.</summary>
    [Fact]
    public async Task FixedScopeMustEqualToolScope()
    {
        var h = Harness(EngineLike(new List<string>()));
        await h.OpenAsync();
        var launches = h.Fake.Sessions[0].Commands.Count;

        var call = h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: "{\"secureTextRef\":{\"credentialScope\":\"another-scope\"}}");
        var outcome = await RunAsync(h, call);

        Assert.True(outcome.Refused);
        Assert.Equal(BrowserErrorCodes.SecureTextScopeMismatch, outcome.ErrorCode);
        Assert.Equal(0, h.Leaser.Leased);
        Assert.Equal(launches, h.Fake.Sessions[0].Commands.Count);
        Assert.Contains(h.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.Contains(BrowserErrorCodes.SecureTextScopeMismatch, StringComparison.Ordinal));
    }

    /// <summary>BE-C18: a model argument carrying secureTextRef is refused whatever the tool fixes; nothing is leased.</summary>
    [Fact]
    public async Task ModelCannotSupplySecureTextRef()
    {
        var h = Harness(EngineLike(new List<string>()));
        await h.OpenAsync();

        var outcome = await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + ",\"secureTextRef\":{\"credentialScope\":\"" + Scope + "\"}}", fixedParameters: FixedSecure));

        Assert.Equal(BrowserErrorCodes.InvalidArguments, outcome.ErrorCode);
        Assert.Equal(0, h.Leaser.Leased);
    }

    /// <summary>BE-C28: a secure reference injected into the fixed parameters of any other operation is refused and the Broker double is never called.</summary>
    [Fact]
    public async Task OnlyTypeIntoResolvesSecureText()
    {
        var h = Harness(EngineLike(new List<string>()));
        await h.OpenAsync();
        foreach (var op in new[] { "set_text", "click", "send_hotkey", "select_item", "handle_dialog", "navigate_to_url", "get_text", "upload_file", "hover" })
        {
            var outcome = await RunAsync(h, h.Call(op, "{\"target\":" + Target + ",\"text\":\"x\",\"keys\":[\"a\"],\"action\":\"accept\",\"url\":\"http://allowed.test:7801/\",\"item\":\"x\",\"fileRefs\":[\"x\"]}", fixedParameters: FixedSecure));
            Assert.Equal(BrowserErrorCodes.InvalidArguments, outcome.ErrorCode);
        }

        Assert.Equal(0, h.Leaser.Leased);
    }

    /// <summary>BE-C21 and BE-C23, BE-C24: the delivery audit (required) and the secure-text audit are written before the engine types; the output is {succeeded} only; the marker is in no sink.</summary>
    [Fact]
    public async Task AuditsAreWrittenBeforeTypingAndNoSinkHoldsTheMarker()
    {
        var order = new List<string>();
        RuntimeHarness? holder = null;
        var h = Harness(command =>
        {
            if (command is SecureTypeCommand)
            {
                Assert.Empty(order); // nothing typed yet
                Assert.DoesNotContain("secure_text.used", holder!.Audit.Names); // and nothing audited yet: the engine writes the record, then types
            }

            return EngineLike(order)(command);
        });
        holder = h;
        await h.OpenAsync();

        var outcome = await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure));

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        var result = JsonNode.Parse(outcome.ResultJson!)!.AsObject();
        Assert.Equal(new[] { "succeeded", "untrusted" }, result.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        var used = h.Audit.Events.Single(e => e.Event == "secure_text.used");
        var delivery = h.DeliveryAudit.Records.Single(r => r.Delivery.Delivered);
        Assert.True(delivery.Required);
        Assert.Equal("browser", delivery.Delivery.ConnectorId);
        Assert.Equal(Scope, delivery.Delivery.ScopeName);
        Assert.Equal(new[] { "typed" }, order);
        Assert.Equal(1, h.Leaser.Leased);
        Assert.Equal(1, h.Leaser.Revoked);
        Assert.Equal(h.Catalog.TenantId, h.Leaser.Tenants.Single());
        foreach (var sink in new[] { outcome.ResultJson!, h.Audit.Text, string.Join('\n', h.DeliveryAudit.Records.Select(r => r.Delivery.ToString())), h.Logs.Text, string.Join('\n', h.Evidence.Artifacts.Select(a => Convert.ToBase64String(a.Content))) })
        {
            Assert.DoesNotContain(h.Leaser.Marker, sink, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(h.Leaser.Marker)), sink, StringComparison.Ordinal);
        }

        Assert.NotNull(used.Detail);
    }

    /// <summary>BE-C21 (what the runtime owns): when the required delivery audit cannot be written the callback the engine calls before typing throws, the step answers BROWSER_AUDIT_FAILED, and the lease is revoked. That nothing is typed is proven by the live AuditFailureMeansNothingTyped (page input counters stay at zero).</summary>
    [Fact]
    public async Task AuditFailureFailsTheStepAndRevokesTheLease()
    {
        var callbackThrew = false;
        var h = Harness(command =>
        {
            if (command is SecureTypeCommand secure)
            {
                try
                {
                    secure.Context.BeforeTypingAsync(new SecureTextFacts("allowed.test", "password", 0), CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException)
                {
                    callbackThrew = true;
                    secure.Secret.Clear();
                    return BrowserCommandResult.Fail(BrowserErrorCodes.AuditFailed);
                }
            }

            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true });
        });
        await h.OpenAsync();
        h.DeliveryAudit.FailRequired = true;

        var outcome = await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure));

        Assert.False(outcome.IsOk);
        Assert.Equal(BrowserErrorCodes.AuditFailed, outcome.ErrorCode);
        Assert.True(callbackThrew);
        Assert.Equal(1, h.Leaser.Leased);
        Assert.Equal(h.Leaser.Leased, h.Leaser.Revoked);
        Assert.DoesNotContain(h.Audit.Events, e => e.Event == "secure_text.used");
    }

    /// <summary>BE-C22: the lease is revoked at step end on every path: success, an engine refusal after the lease, a failure after the lease, and cancellation.</summary>
    [Fact]
    public async Task LeaseRevokedAtStepEnd()
    {
        var order = new List<string>();
        var h = Harness(EngineLike(order));
        await h.OpenAsync();
        await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure));
        Assert.Equal((1, 1), (h.Leaser.Leased, h.Leaser.Revoked));

        h.Fake.Handler = EngineLike(order, BrowserErrorCodes.SecureTextHostNotAllowed);
        var refused = await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, refused.ErrorCode);
        Assert.True(refused.Refused);
        Assert.Equal((2, 2), (h.Leaser.Leased, h.Leaser.Revoked));
        Assert.Contains(h.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextHostNotAllowed, StringComparison.Ordinal));
        Assert.Contains(h.DeliveryAudit.Records, r => !r.Delivery.Delivered && r.Delivery.ReasonCode == BrowserErrorCodes.SecureTextHostNotAllowed);

        h.Fake.Handler = _ => BrowserCommandResult.Fail(BrowserErrorCodes.ElementNotFound);
        Assert.Equal(BrowserErrorCodes.ElementNotFound, (await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure))).ErrorCode);
        Assert.Equal((3, 3), (h.Leaser.Leased, h.Leaser.Revoked));

        h.Fake.Handler = _ => throw new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure)));
        Assert.Equal((4, 4), (h.Leaser.Leased, h.Leaser.Revoked));
    }

    /// <summary>BE-C22: a lease the Broker refuses is CREDENTIAL_UNAVAILABLE, a refusal; no command reaches the session.</summary>
    [Fact]
    public async Task FailedLeaseIsARefusalAndNothingRuns()
    {
        var h = Harness(EngineLike(new List<string>()));
        await h.OpenAsync();
        var before = h.Fake.Sessions[0].Commands.Count;
        h.Leaser.Fail = true;

        var outcome = await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure));

        Assert.True(outcome.Refused);
        Assert.Equal(BrowserErrorCodes.CredentialUnavailable, outcome.ErrorCode);
        Assert.Equal(before, h.Fake.Sessions[0].Commands.Count);
        Assert.DoesNotContain("injected", outcome.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>BE-C43: references that are not artifacts of the run (a path, a UNC share, a parent path, a foreign id) are UPLOAD_NOT_FOUND with the same answer; no command is run.</summary>
    [Fact]
    public async Task PathArgumentRefused()
    {
        var h = Harness(EngineLike(new List<string>()));
        await h.OpenAsync();
        var before = h.Fake.Sessions[0].Commands.Count;
        foreach (var reference in new[] { "C:\\\\Windows\\\\win.ini", "..\\\\..\\\\x", "\\\\\\\\server\\\\share", Guid.NewGuid().ToString("D") })
        {
            var outcome = await RunAsync(h, h.Call("upload_file", "{\"fileRefs\":[\"" + reference + "\"]}"));
            Assert.Equal(BrowserErrorCodes.UploadNotFound, outcome.ErrorCode);
            Assert.True(outcome.Refused);
        }

        Assert.Equal(before, h.Fake.Sessions[0].Commands.Count);
        Assert.Empty(h.Audit.Events.Where(e => e.Event == "file.uploaded"));
    }

    /// <summary>BE-C43: an artifact of the run resolves; the command carries the files and the required audit callback, which the engine calls before it sets them.</summary>
    [Fact]
    public async Task UploadFromArtifactStore()
    {
        var id = Guid.NewGuid().ToString("D");
        var h = Harness(command =>
        {
            if (command is UploadFilesCommand upload)
            {
                upload.BeforeUploadAsync("allowed.test", CancellationToken.None).GetAwaiter().GetResult();
                return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["fileCount"] = upload.Files.Count });
            }

            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" });
        });
        h.Uploads.Files[id] = new UploadFile("invoice.pdf", new byte[] { 1, 2, 3 });
        await h.OpenAsync();

        var outcome = await RunAsync(h, h.Call("upload_file", "{\"fileRefs\":[\"" + id + "\"]}"));

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        Assert.Equal(1, JsonNode.Parse(outcome.ResultJson!)!["fileCount"]!.GetValue<int>());
        Assert.Contains(h.Audit.Events, e => e.Event == "file.uploaded" && e.Detail.StartsWith("1|3|allowed.test", StringComparison.Ordinal));
        Assert.DoesNotContain("invoice", h.Audit.Text, StringComparison.Ordinal);
    }

    /// <summary>BE-C44: a Runner short of memory answers BROWSER_BUSY (retryable) before anything is launched.</summary>
    [Fact]
    public async Task MemoryFloorIsBusyBeforeLaunch()
    {
        var h = Harness(freeMemory: 10);

        var outcome = await RunAsync(h, h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\"}"));

        Assert.Equal(BrowserErrorCodes.Busy, outcome.ErrorCode);
        Assert.True(outcome.Retryable);
        Assert.Equal(0, h.Fake.Launches);
    }

    /// <summary>BE-C44, BE-C17: a limit hit during a session is BROWSER_RESOURCE_LIMIT, not retryable, and the session is closed and removed; BROWSER_BUSY is the only retryable code.</summary>
    [Fact]
    public async Task ResourceLimitDuringASessionIsNotRetryableAndClosesIt()
    {
        var h = Harness(command => command is NavigateCommand n && n.Operation == "open_browser"
            ? BrowserCommandResult.Ok(new JsonObject { ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" })
            : BrowserCommandResult.Fail(BrowserErrorCodes.ResourceLimit));
        await h.OpenAsync();

        var outcome = await RunAsync(h, h.Call("click", "{\"target\":" + Target + "}"));

        Assert.Equal(BrowserErrorCodes.ResourceLimit, outcome.ErrorCode);
        Assert.False(outcome.Retryable);
        Assert.Equal(0, h.Registry.Count);
        Assert.True(h.Fake.Sessions[0].Closed);
        Assert.Contains(h.Audit.Events, e => e.Event == "closed" && e.Detail.StartsWith("resourceLimit", StringComparison.Ordinal));
        foreach (var code in new[] { BrowserErrorCodes.ResourceLimit, BrowserErrorCodes.SessionLost, BrowserErrorCodes.AuditFailed, BrowserErrorCodes.OutboundBlocked, BrowserErrorCodes.UploadNotFound, BrowserErrorCodes.SecureTextHostNotAllowed })
        {
            Assert.False(BrowserErrorCodes.IsRetryable(code));
        }

        Assert.True(BrowserErrorCodes.IsRetryable(BrowserErrorCodes.Busy));
    }

    /// <summary>BE-C56: the open record is REQUIRED; when it cannot be written the browser is closed, nothing stays registered and the step fails BROWSER_AUDIT_FAILED.</summary>
    [Fact]
    public async Task SessionOpenAuditFailureClosesSession()
    {
        var h = Harness();
        h.Audit.FailRequired = true;

        var outcome = await RunAsync(h, h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\"}"));

        Assert.Equal(BrowserErrorCodes.AuditFailed, outcome.ErrorCode);
        Assert.Equal(0, h.Registry.Count);
        Assert.True(h.Fake.Sessions.Single().Closed);
        Assert.False(outcome.IsOk);
    }

    /// <summary>BE-C32 and BE-C34: the evidence ids of a failure reach the model-safe message (ids only); the revision, not the arguments, decides what is recorded.</summary>
    [Fact]
    public async Task FailureEvidenceIdsReachTheMessage()
    {
        var evidence = Guid.NewGuid();
        var h = Harness(command => command is NavigateCommand n && n.Operation == "open_browser"
            ? BrowserCommandResult.Ok(new JsonObject { ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" })
            : new BrowserCommandResult(BrowserErrorCodes.ElementNotFound, new JsonObject { ["evidence"] = new JsonArray(evidence.ToString("D")) }));
        await h.OpenAsync();

        var outcome = await RunAsync(h, h.Call("click", "{\"target\":" + Target + ",\"screenshotOnFailure\":false}"));

        Assert.Equal(BrowserErrorCodes.InvalidArguments, outcome.ErrorCode); // an evidence setting is never an argument
        var failed = await RunAsync(h, h.Call("click", "{\"target\":" + Target + "}"));
        Assert.Equal(BrowserErrorCodes.ElementNotFound, failed.ErrorCode);
        Assert.Contains(evidence.ToString("D"), failed.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>BE-C32: evidence defaults (on failure on, per step off, trace off) come from the connection revision only, and a non-boolean flag fails closed.</summary>
    [Fact]
    public void OnlyRevisionControlsEvidence()
    {
        Assert.True(BrowserConnectionSettings.TryParse("https://allowed.test/", "{}", out var defaults));
        Assert.Equal(new AgentPlatform.BrowserEngine.Application.Sessions.BrowserEvidenceSettings(true, false, false), defaults.Evidence);
        Assert.True(BrowserConnectionSettings.TryParse("https://allowed.test/", "{\"screenshotOnFailure\":false,\"screenshotPerStep\":true,\"trace\":true}", out var set));
        Assert.Equal(new AgentPlatform.BrowserEngine.Application.Sessions.BrowserEvidenceSettings(false, true, true), set.Evidence);
        Assert.False(BrowserConnectionSettings.TryParse("https://allowed.test/", "{\"trace\":\"yes\"}", out _));
        Assert.True(BrowserConnectionSettings.TryParse("https://allowed.test/", "{\"sessionMode\":\"node\"}", out var node));
        Assert.Equal(AgentPlatform.BrowserEngine.Application.Sessions.BrowserSessionMode.PerNode, node.Mode);
    }

    /// <summary>F2 (gate): a revision activated while a call waits for the session's gate is caught by the re-check after the gate: the step is refused CONNECTION_CHANGED (not retryable), nothing reaches the browser, the session is closed.</summary>
    [Fact]
    public async Task RevisionActivatedWhileWaitingForTheGateRefusesTheStep()
    {
        var h = Harness();
        var handle = await h.OpenAsync();
        var entry = h.Registry.ForRun(h.DefaultRun).Single();
        var commandsBefore = h.Fake.Sessions[0].Commands.Count;

        await entry.Gate.WaitAsync(); // another command holds the session
        var findsBefore = h.Catalog.FindCalls;
        var pending = h.Runtime.RunAsync(h.Call("get_page_url", "{\"sessionId\":\"" + handle + "\"}"), CancellationToken.None);
        for (var i = 0; i < 500 && h.Catalog.FindCalls == findsBefore; i++)
        {
            await Task.Delay(10); // wait until the call has passed its own revision check and is queued on the gate
        }

        Assert.True(h.Catalog.FindCalls > findsBefore, "control: the call read the connection before waiting for the gate");
        Assert.False(pending.IsCompleted, "control: the call is waiting for the gate");
        h.Catalog.RevisionId = Guid.NewGuid(); // a new revision becomes active while it waits
        entry.Gate.Release();
        var outcome = await pending;

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Refused);
        Assert.Equal(BrowserErrorCodes.ConnectionChanged, outcome.ErrorCode);
        Assert.False(outcome.Retryable);
        Assert.Equal(commandsBefore, h.Fake.Sessions[0].Commands.Count);
        Assert.True(h.Fake.Sessions[0].Closed);
        Assert.Equal(0, h.Registry.Count);
        Assert.Contains(h.Audit.ClosedRecords, r => r.Reason == "connectionChanged");
    }

    /// <summary>F2 (typing): a revision switched between the lease and the moment of typing is caught in the host-allowed callback: nothing is typed, the step is refused CONNECTION_CHANGED (not retryable), the refusal is audited with that reason, the session is closed and the lease is revoked.</summary>
    [Fact]
    public async Task RevisionSwitchedBetweenLeaseAndTypingRefusesAndTypesNothing()
    {
        var order = new List<string>();
        RuntimeHarness? holder = null;
        var h = Harness(command =>
        {
            if (command is SecureTypeCommand secure)
            {
                Assert.Equal(1, holder!.Leaser.Leased); // the lease exists already
                holder.Catalog.RevisionId = Guid.NewGuid(); // the revision is switched after the lease, before typing
                if (!secure.Context.HostAllowedAsync("allowed.test", CancellationToken.None).GetAwaiter().GetResult()) // asked at the moment of typing, like the engine does
                {
                    secure.Context.RefusedAsync(BrowserErrorCodes.SecureTextHostNotAllowed, "allowed.test", CancellationToken.None).GetAwaiter().GetResult();
                    secure.Secret.Clear();
                    return BrowserCommandResult.Fail(BrowserErrorCodes.SecureTextHostNotAllowed);
                }

                order.Add("typed");
            }

            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true });
        });
        holder = h;
        await h.OpenAsync();

        var outcome = await RunAsync(h, h.Call("type_into", "{\"target\":" + Target + "}", fixedParameters: FixedSecure));

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Refused);
        Assert.Equal(BrowserErrorCodes.ConnectionChanged, outcome.ErrorCode);
        Assert.False(outcome.Retryable);
        Assert.Empty(order); // nothing typed
        Assert.True(h.Fake.Sessions[0].Closed);
        Assert.Equal(0, h.Registry.Count);
        Assert.Equal(1, h.Leaser.Revoked);
        Assert.Contains(h.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.ConnectionChanged, StringComparison.Ordinal));
        Assert.DoesNotContain(h.Audit.Events, e => e.Event == "secure_text.used");
        Assert.Contains(h.Audit.ClosedRecords, r => r.Reason == "connectionChanged");
    }
}
