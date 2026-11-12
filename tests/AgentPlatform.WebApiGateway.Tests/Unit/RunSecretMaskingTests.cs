// File: RunSecretMaskingTests.cs
// build-asset-secrets: unit tests for the Gateway's secret masking and URL query removal.
//   * RunSecretMasker: raw, JSON-escaped and URL-escaped forms, JSON held in strings (nested), numbers,
//     keys, longest-first, empty secrets skipped, inert pass-through, fail closed, withheld property names.
//   * RunHistoryParser.ExtractAssetSnapshot: new shape, old shape (no IsSecret), engine "$type" noise,
//     no lookup recorded, unreadable result.
//   * RunSecretMaskerFactory: snapshot secrets UNION names secret now; fail closed on an unreadable snapshot
//     and on a failed lookup; old histories mask nothing.
//   * RunUrlQueryRemover: query, fragment, userinfo, ports, embedded in prose, nested JSON, linear time.
//   * RunStepDetailsService: the chain order (mask, redact, URL removal, cut) and WithheldProperties.

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using RunSummary = AgentPlatform.WebApiGateway.Application.Dtos.RunSummary;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Secret masking and URL query removal, without a database.</summary>
public sealed class RunSecretMaskingTests
{
    private const string Secret = "s3cr3t-VALUE-9f2a";
    private const string Marker = IRunSecretMasker.Marker;

    private static RunSecretMasker Masker(params string[] secrets) => new(secrets, failedClosed: false, NullLogger.Instance);

    // ------------------------------------------------------------------ masker

    /// <summary>An inert masker returns the very same text, without re-serialising it.</summary>
    [Fact]
    public void Inert_ReturnsInputUntouched()
    {
        const string payload = "{ \"a\" :   1 }";
        Assert.Same(payload, RunSecretMasker.Inert.Mask(payload));
        Assert.True(RunSecretMasker.Inert.IsInert);
    }

    /// <summary>The raw value is replaced in plain text and as a whole JSON value.</summary>
    [Fact]
    public void Mask_ReplacesTheRawValue_InTextAndJson()
    {
        var masker = Masker(Secret);
        Assert.Equal($"Bearer {Marker} sent", masker.Mask($"Bearer {Secret} sent"));
        Assert.Equal($"{{\"Body\":\"{Marker}\"}}", masker.Mask($"{{\"Body\":\"{Secret}\"}}"));
        Assert.DoesNotContain(Secret, masker.Mask($"{{\"a\":[\"x {Secret} y\"]}}"));
    }

    /// <summary>A value with quotes and backslashes is found in its decoded form, and in text that holds its JSON-escaped form.</summary>
    [Fact]
    public void Mask_ReplacesTheJsonEscapedForm()
    {
        var tricky = "pa\"ss\\word\nline";
        var masker = Masker(tricky);

        // Valid JSON: the parser decodes the string, so the raw match works.
        var json = JsonSerializer.Serialize(new { k = "prefix " + tricky });
        Assert.DoesNotContain("ss", masker.Mask(json)!.Replace("[secret withheld]", string.Empty).Replace("prefix", string.Empty).Replace("\"k\"", string.Empty));

        // Not JSON (truncated): the escaped form inside the text is replaced as text.
        var escaped = JsonSerializer.Serialize(tricky)[1..^1];
        var truncated = "{\"k\":\"" + escaped + "\" , \"more\":";
        var result = masker.Mask(truncated)!;
        Assert.DoesNotContain(escaped, result);
        Assert.Contains(Marker, result);
    }

    /// <summary>JSON held in a string (a connector body) is unwrapped and masked inside, at several layers.</summary>
    [Fact]
    public void Mask_RecursesIntoJsonHeldInStrings()
    {
        var masker = Masker(Secret);
        var inner = JsonSerializer.Serialize(new { token = "x", note = $"use {Secret}", deeper = JsonSerializer.Serialize(new { v = Secret }) });
        var outer = JsonSerializer.Serialize(new { Body = inner });

        var result = masker.Mask(outer)!;

        Assert.DoesNotContain(Secret, result);
        Assert.Contains(Marker, result);
        using var document = JsonDocument.Parse(result);
        using var body = JsonDocument.Parse(document.RootElement.GetProperty("Body").GetString()!);
        Assert.Contains(Marker, body.RootElement.GetProperty("note").GetString());
    }

    /// <summary>A number whose text equals a secret is masked, and keys are masked too.</summary>
    [Fact]
    public void Mask_ReplacesANumberAndAKey()
    {
        var masker = Masker("12345678");
        Assert.Equal($"{{\"pin\":\"{Marker}\",\"other\":7}}", masker.Mask("{\"pin\":12345678,\"other\":7}"));
        Assert.Equal($"{{\"{Marker}\":1}}", masker.Mask("{\"12345678\":1}"));
    }

    /// <summary>A secret that contains another secret is replaced whole (longest first), and an empty secret is ignored.</summary>
    [Fact]
    public void Mask_ReplacesLongestFirst_AndIgnoresEmptySecrets()
    {
        var masker = Masker("abcdefgh", "abcdefghijkl", string.Empty);
        Assert.Equal($"{Marker}", masker.Mask("abcdefghijkl"));
        Assert.Equal("nothing here", Masker(string.Empty).Mask("nothing here"));
        Assert.True(Masker(string.Empty).IsInert);
    }

    /// <summary>A URL-encoded copy of the value is masked too.</summary>
    [Fact]
    public void Mask_ReplacesTheUrlEncodedForm()
    {
        var masker = Masker("a b&c d=e");
        Assert.DoesNotContain("a%20b%26c%20d%3De", masker.Mask("https://x.test/?k=a%20b%26c%20d%3De")!);
    }

    /// <summary>Valid JSON too deep to walk is withheld, never passed through.</summary>
    [Fact]
    public void Mask_WithholdsOverDeepJson()
    {
        var masker = Masker(Secret);
        var deep = new string('[', 600) + Secret.Length + new string(']', 600);
        Assert.Null(masker.Mask(deep));
    }

    /// <summary>A failed-closed masker withholds every non-empty payload and passes null and empty through.</summary>
    [Fact]
    public void FailedClosed_WithholdsEverything()
    {
        Assert.Null(RunSecretMasker.FailedClosed.Mask("anything"));
        Assert.Null(RunSecretMasker.FailedClosed.Mask("{}"));
        Assert.Equal(string.Empty, RunSecretMasker.FailedClosed.Mask(string.Empty));
        Assert.Null(RunSecretMasker.FailedClosed.Mask(null));
    }

    /// <summary>Only a top-level input property whose whole value is a secret is listed.</summary>
    [Fact]
    public void FindWithheldProperties_ListsWholeValueMatchesOnly()
    {
        var masker = Masker(Secret);
        var input = JsonSerializer.Serialize(new
        {
            properties = new { Key = Secret, Url = "https://x/" + Secret, Plain = "hello", Nested = JsonSerializer.Serialize(new { a = Secret }) },
            previousOutput = Secret,
        });

        Assert.Equal(new[] { "Key" }, masker.FindWithheldProperties(input));
        Assert.Empty(RunSecretMasker.Inert.FindWithheldProperties(input));
        Assert.Empty(masker.FindWithheldProperties("not json"));
        Assert.Empty(masker.FindWithheldProperties(null));
    }

    // ------------------------------------------------------------------ snapshot parsing

    private static string HistoryWithLookup(string resultJson, bool completed = true)
    {
        var events = new List<object>
        {
            new Dictionary<string, object?> { ["EventType"] = 4, ["EventId"] = 0, ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.LoadGraphActivity" },
            new Dictionary<string, object?> { ["EventType"] = 5, ["TaskScheduledId"] = 0, ["Result"] = "{}" },
            new Dictionary<string, object?> { ["EventType"] = 4, ["EventId"] = 1, ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.ResolveAssetsActivity" },
        };
        if (completed)
        {
            events.Add(new Dictionary<string, object?> { ["EventType"] = 5, ["TaskScheduledId"] = 1, ["Result"] = resultJson });
        }

        return JsonSerializer.Serialize(events);
    }

    private static string Lookup(string name, string valueJson, bool? isSecret) =>
        "{\"$type\":\"X.ResolveAssetsResult, X\",\"Assets\":{\"$type\":\"System.Collections.Generic.Dictionary`2[[System.String],[X.AssetBindingValue]]\",\""
        + name + "\":{\"$type\":\"X.AssetBindingValue, X\",\"Kind\":0,\"ValueJson\":" + JsonSerializer.Serialize(valueJson)
        + (isSecret is null ? string.Empty : ",\"IsSecret\":" + (isSecret.Value ? "true" : "false")) + "}}}";

    /// <summary>The new shape reads IsSecret, skipping the engine's type markers.</summary>
    [Fact]
    public void Snapshot_NewShape_ReadsIsSecret()
    {
        var snapshot = RunHistoryParser.ExtractAssetSnapshot(HistoryWithLookup(Lookup("Tok", JsonSerializer.Serialize(Secret), true)));
        Assert.Equal(AssetSnapshotStatus.Read, snapshot.Status);
        var entry = Assert.Single(snapshot.Entries);
        Assert.Equal("Tok", entry.Name);
        Assert.True(entry.IsSecret);
        Assert.Equal(JsonSerializer.Serialize(Secret), entry.ValueJson);
    }

    /// <summary>An old record with no IsSecret field reads as not secret.</summary>
    [Fact]
    public void Snapshot_OldShape_ReadsIsSecretFalse()
    {
        var snapshot = RunHistoryParser.ExtractAssetSnapshot(HistoryWithLookup(Lookup("Tok", "\"v\"", null)));
        Assert.Equal(AssetSnapshotStatus.Read, snapshot.Status);
        Assert.False(snapshot.Entries[0].IsSecret);
    }

    /// <summary>No lookup, a lookup that never completed, null and invalid history are all "none".</summary>
    [Fact]
    public void Snapshot_WhenNothingRecorded_IsNone()
    {
        Assert.Equal(AssetSnapshotStatus.None, RunHistoryParser.ExtractAssetSnapshot(null).Status);
        Assert.Equal(AssetSnapshotStatus.None, RunHistoryParser.ExtractAssetSnapshot("not json").Status);
        Assert.Equal(AssetSnapshotStatus.None, RunHistoryParser.ExtractAssetSnapshot("[]").Status);
        Assert.Equal(AssetSnapshotStatus.None, RunHistoryParser.ExtractAssetSnapshot(HistoryWithLookup("{}", completed: false)).Status);
    }

    /// <summary>A completed result that cannot be understood is unreadable, which the caller must fail closed on.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"Assets\":5}")]
    [InlineData("{\"Assets\":{\"A\":5}}")]
    [InlineData("{\"Assets\":{\"A\":{\"Kind\":0,\"ValueJson\":5}}}")]
    [InlineData("{\"Assets\":{\"A\":{\"Kind\":0,\"ValueJson\":\"1\",\"IsSecret\":\"yes\"}}}")]
    public void Snapshot_WhenResultIsMalformed_IsUnreadable(string result) =>
        Assert.Equal(AssetSnapshotStatus.Unreadable, RunHistoryParser.ExtractAssetSnapshot(HistoryWithLookup(result)).Status);

    // ------------------------------------------------------------------ factory

    private static readonly TenantId Tenant = new(Guid.NewGuid());

    private static RunSecretMaskerFactory Factory(FakeSecretAssetNameReader reader) => new(reader, new FakeRunTraceSource(), NullLogger<RunSecretMaskerFactory>.Instance);

    /// <summary>A snapshot-secret value is masked even when the name is not flagged now.</summary>
    [Fact]
    public async Task Factory_MasksSnapshotSecrets()
    {
        var masker = await Factory(new FakeSecretAssetNameReader()).CreateAsync(HistoryWithLookup(Lookup("Tok", JsonSerializer.Serialize(Secret), true)), Tenant);
        Assert.Equal(Marker, masker.Mask(Secret));
    }

    /// <summary>A name flagged secret AFTER the run started is masked too, using the value the run saw.</summary>
    [Fact]
    public async Task Factory_MasksNamesFlaggedSecretAfterTheRun()
    {
        var reader = new FakeSecretAssetNameReader();
        reader.SecretNames.Add("tok"); // different case on purpose: the comparison is case-insensitive.
        var masker = await Factory(reader).CreateAsync(HistoryWithLookup(Lookup("Tok", JsonSerializer.Serialize(Secret), null)), Tenant);
        Assert.Equal($"x {Marker}", masker.Mask($"x {Secret}"));
    }

    /// <summary>A plain asset that is not secret anywhere is not masked, and the factory is inert.</summary>
    [Fact]
    public async Task Factory_LeavesNonSecretAssetsAlone()
    {
        var masker = await Factory(new FakeSecretAssetNameReader()).CreateAsync(HistoryWithLookup(Lookup("Plain", "\"visible\"", false)), Tenant);
        Assert.True(masker.IsInert);
        Assert.Equal("visible", masker.Mask("visible"));
    }

    /// <summary>A name that is secret elsewhere but held a number here masks nothing (no "5" everywhere).</summary>
    [Fact]
    public async Task Factory_DoesNotMaskANonStringValueOfANameSecretElsewhere()
    {
        var reader = new FakeSecretAssetNameReader();
        reader.SecretNames.Add("Limit");
        var masker = await Factory(reader).CreateAsync(HistoryWithLookup(Lookup("Limit", "5", false)), Tenant);
        Assert.True(masker.IsInert);
    }

    /// <summary>Old histories (no lookup) mask nothing and never ask the reader.</summary>
    [Fact]
    public async Task Factory_OldHistoryWithoutALookup_IsInert_AndMakesNoQuery()
    {
        var reader = new FakeSecretAssetNameReader();
        var masker = await Factory(reader).CreateAsync("[]", Tenant);
        Assert.True(masker.IsInert);
        Assert.Equal(0, reader.Calls);
    }

    /// <summary>An unreadable snapshot fails closed.</summary>
    [Fact]
    public async Task Factory_UnreadableSnapshot_FailsClosed()
    {
        var masker = await Factory(new FakeSecretAssetNameReader()).CreateAsync(HistoryWithLookup("{\"Assets\":5}"), Tenant);
        Assert.Null(masker.Mask("anything"));
    }

    /// <summary>A failing name lookup fails closed.</summary>
    [Fact]
    public async Task Factory_FailedLookup_FailsClosed()
    {
        var reader = new FakeSecretAssetNameReader { Throw = new InvalidOperationException("db down") };
        var masker = await Factory(reader).CreateAsync(HistoryWithLookup(Lookup("Tok", "\"v\"", false)), Tenant);
        Assert.Null(masker.Mask("anything"));
    }

    // ------------------------------------------------------------------ URL query removal

    /// <summary>Queries and fragments go; scheme, host, port and path stay.</summary>
    [Theory]
    [InlineData("https://host/path?sig=abc", "https://host/path?[query removed]")]
    [InlineData("https://host:8443/a/b?x=1&y=2#frag", "https://host:8443/a/b?[query removed]")]
    [InlineData("https://host/path#frag", "https://host/path?[query removed]")]
    [InlineData("https://host?sig=abc", "https://host?[query removed]")]
    [InlineData("HTTP://Host/Path?K=V", "HTTP://Host/Path?[query removed]")]
    [InlineData("https://host/path", "https://host/path")]
    [InlineData("https://user:pass@host/path", "https://host/path")]
    [InlineData("https://user:p@ss@host:81/p?q=1", "https://host:81/p?[query removed]")]
    [InlineData("https://hooks.slack.com/services/T0/B0/XXXX", "https://hooks.slack.com/services/T0/B0/XXXX")]
    public void Url_IsReducedToSchemeHostPortPath(string input, string expected) =>
        Assert.Equal(expected, RunUrlQueryRemover.StripText(input));

    /// <summary>Addresses embedded in longer text are cleaned and the rest of the text is kept.</summary>
    [Fact]
    public void Url_EmbeddedInProse_IsCleaned()
    {
        Assert.Equal(
            "call https://x/y?[query removed] now, then http://a.test/b?[query removed] done",
            RunUrlQueryRemover.StripText("call https://x/y?sig=abc now, then http://a.test/b?k=v#z done"));
        Assert.Equal("no urls here, and httpx://not-one", RunUrlQueryRemover.StripText("no urls here, and httpx://not-one"));
        Assert.Equal("ftp://h/p?x=1", RunUrlQueryRemover.StripText("ftp://h/p?x=1"));
    }

    /// <summary>JSON values, JSON held in strings, and arrays are all covered, and the result is still JSON.</summary>
    [Fact]
    public void Url_InJsonAndNestedJson_IsCleaned()
    {
        var inner = JsonSerializer.Serialize(new { callback = "https://cb.test/hook?token=zzz", list = new[] { "https://l.test/a?b=c" } });
        var payload = JsonSerializer.Serialize(new { properties = new { Url = "https://api.test/v1?appid=KEY&q=1", Body = inner }, n = 1 });

        var result = RunUrlQueryRemover.Strip(payload)!;

        Assert.DoesNotContain("appid", result);
        Assert.DoesNotContain("zzz", result);
        Assert.DoesNotContain("b=c", result);
        using var document = JsonDocument.Parse(result);
        Assert.Equal("https://api.test/v1?[query removed]", document.RootElement.GetProperty("properties").GetProperty("Url").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("n").GetInt32());
    }

    /// <summary>Running the remover twice equals running it once, and a literal marker cannot hide a query glued after it.</summary>
    [Fact]
    public void Url_IsIdempotent_AndALiteralMarkerCannotHideAQuery()
    {
        var once = RunUrlQueryRemover.StripText("a https://h/p?sig=1 b https://u:p@h2/x#f c");
        Assert.Equal("a https://h/p?[query removed] b https://h2/x?[query removed] c", once);
        Assert.Equal(once, RunUrlQueryRemover.StripText(once));

        Assert.Equal("https://h/p?[query removed]", RunUrlQueryRemover.StripText("https://h/p?[query removed]&sig=abc"));
        Assert.Equal("https://h/p?[query removed] tail", RunUrlQueryRemover.StripText("https://h/p?[query removed] tail"));
    }

    /// <summary>Null and empty pass through; over-deep JSON is withheld.</summary>
    [Fact]
    public void Url_NullEmptyAndOverDeep()
    {
        Assert.Null(RunUrlQueryRemover.Strip(null));
        Assert.Equal(string.Empty, RunUrlQueryRemover.Strip(string.Empty));
        Assert.Null(RunUrlQueryRemover.Strip(new string('[', 600) + "1" + new string(']', 600)));
    }

    /// <summary>Pathological text (many "http", very long tokens) is scanned in linear time.</summary>
    [Fact]
    public void Url_PathologicalInput_IsLinear()
    {
        var manyHttp = string.Concat(Enumerable.Repeat("http", 200_000));
        var longUrl = "https://h/" + new string('a', 500_000) + "?" + new string('b', 500_000);
        var manyUrls = string.Concat(Enumerable.Repeat("https://h/p?q=1 ", 50_000));

        var watch = Stopwatch.StartNew();
        RunUrlQueryRemover.StripText(manyHttp);
        var longResult = RunUrlQueryRemover.StripText(longUrl);
        var manyResult = RunUrlQueryRemover.StripText(manyUrls);
        watch.Stop();

        Assert.EndsWith("?[query removed]", longResult);
        Assert.DoesNotContain("q=1", manyResult);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"URL scanning took {watch.Elapsed}.");
    }

    // ------------------------------------------------------------------ service chain

    private static string Step(string props, string? previous = null)
    {
        var properties = new Dictionary<string, object> { ["$type"] = "System.Collections.ObjectModel.ReadOnlyDictionary`2[[System.String],[System.String]]" };
        foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(props)!)
        {
            properties[pair.Key] = pair.Value;
        }

        var context = new Dictionary<string, object?>
        {
            ["NodeId"] = "n1", ["NodeType"] = "toolkit.http", ["Properties"] = properties, ["NodeVisitCount"] = 1,
            ["PreviousOutputPayloadJson"] = previous, ["ExternalEventPayloadJson"] = null,
        };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4, ["EventId"] = 2, ["Timestamp"] = "2026-11-10T10:00:00Z",
            ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity",
            ["Input"] = JsonSerializer.Serialize(new object[] { context }),
        });
    }

    private static string Done(string? output, int status = 0, string? error = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 5, ["TaskScheduledId"] = 2, ["Timestamp"] = "2026-11-10T10:00:01Z",
            ["Result"] = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["NodeId"] = "n1", ["Status"] = status, ["OutputPayloadJson"] = output, ["OutputSummary"] = null,
                ["ErrorCategory"] = status == 1 ? 1 : null, ["ErrorMessage"] = error, ["ExternalEventName"] = null,
            }),
        });

    private static async Task<RunStepDetails> DetailsAsync(string history, FakeSecretAssetNameReader? reader = null)
    {
        var runs = new FakeWorkflowRunReader { ResultSummary = new RunSummary(RunId.New(), RunStatus.Completed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, null) };
        var trace = new FakeRunTraceSource { Trace = new RunTrace(history, null) };
        var redactor = new RunPayloadRedactor(new ObservabilityRunTextRedactionFilterAdapter(new DefaultRedactionFilter()), NullLogger<RunPayloadRedactor>.Instance);
        var service = new RunStepDetailsService(runs, trace, new FakeRunStepUsageReader(), redactor, Factory(reader ?? new FakeSecretAssetNameReader()));
        return (await service.GetStepDetailsAsync(RunId.New(), Tenant, "n1", 1))!;
    }

    /// <summary>A secret bound as a property, echoed in output and quoted in an error is masked everywhere, and the property is listed.</summary>
    [Fact]
    public async Task Service_MasksSecretInInputOutputAndErrors_AndListsTheProperty()
    {
        var lookup = Lookup("ApiKey", JsonSerializer.Serialize(Secret), true);
        var history = "[" + string.Join(",", new[]
        {
            HistoryWithLookup(lookup).TrimStart('[').TrimEnd(']'),
            Step(JsonSerializer.Serialize(new Dictionary<string, string> { ["Key"] = Secret, ["Greeting"] = $"hello {Secret}!", ["Url"] = "https://x.test/p?sig=1" }),
                previous: JsonSerializer.Serialize(new { echo = Secret })),
            Done(JsonSerializer.Serialize(new { echoed = $"got {Secret}", link = "https://x.test/o?k=2" }), 1, $"call failed for {Secret}"),
        }) + "]";

        var details = await DetailsAsync(history);

        Assert.DoesNotContain(Secret, details.Input);
        Assert.DoesNotContain(Secret, details.Output);
        Assert.DoesNotContain(Secret, details.Attempts[0].ErrorMessage);
        Assert.Contains(Marker, details.Input);
        Assert.Contains(Marker, details.Output);
        Assert.Contains(Marker, details.Attempts[0].ErrorMessage);
        Assert.Equal(new[] { "Key" }, details.WithheldProperties);
        Assert.Contains("https://x.test/p?[query removed]", details.Input);
        Assert.Contains("https://x.test/o?[query removed]", details.Output);
        Assert.DoesNotContain("sig=1", details.Input);
    }

    /// <summary>A run whose history has no asset lookup (an old run) renders as before.</summary>
    [Fact]
    public async Task Service_OldHistory_RendersWithoutMasking()
    {
        var history = "[" + Step(JsonSerializer.Serialize(new Dictionary<string, string> { ["Greeting"] = "hello" })) + "," + Done("{\"ok\":true}") + "]";
        var details = await DetailsAsync(history);
        Assert.Contains("hello", details.Input);
        Assert.Equal("{\"ok\":true}", details.Output);
        Assert.Empty(details.WithheldProperties);
    }

    /// <summary>An unreadable recorded lookup withholds the payloads (fail closed) instead of showing them.</summary>
    [Fact]
    public async Task Service_UnreadableLookup_WithholdsPayloads()
    {
        var history = "[" + string.Join(",", new[]
        {
            HistoryWithLookup("{\"Assets\":5}").TrimStart('[').TrimEnd(']'),
            Step(JsonSerializer.Serialize(new Dictionary<string, string> { ["Key"] = Secret })),
            Done("{\"ok\":true}", 1, "boom"),
        }) + "]";

        var details = await DetailsAsync(history);

        Assert.True(details.InputWithheld);
        Assert.True(details.OutputWithheld);
        Assert.Null(details.Input);
        Assert.Null(details.Output);
        Assert.Null(details.Attempts[0].ErrorMessage);
    }

    /// <summary>The cut happens after masking, so a secret straddling the 8,000 character limit cannot be half shown.</summary>
    [Fact]
    public async Task Service_MasksBeforeTheCut()
    {
        var lookup = Lookup("ApiKey", JsonSerializer.Serialize(Secret), true);
        var padded = new string('x', RunStepDetailsService.MaxPayloadLength - 5) + Secret;
        var history = "[" + string.Join(",", new[]
        {
            HistoryWithLookup(lookup).TrimStart('[').TrimEnd(']'),
            Step(JsonSerializer.Serialize(new Dictionary<string, string> { ["A"] = "a" })),
            Done(JsonSerializer.Serialize(new { text = padded })),
        }) + "]";

        var details = await DetailsAsync(history);

        Assert.True(details.OutputTruncated);
        Assert.DoesNotContain(Secret[..4], details.Output!.Substring(details.Output.Length - 20));
        Assert.DoesNotContain("s3cr3t", details.Output);
    }
}
