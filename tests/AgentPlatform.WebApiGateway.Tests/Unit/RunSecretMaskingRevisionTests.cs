// File: RunSecretMaskingRevisionTests.cs
// build-asset-secrets, revision cycle 1: unit tests for the review findings.
//   * escape variants (relaxed/Newtonsoft quote escape, slash escape, "+" for a space, case-insensitive hex);
//   * overlapping secrets and a marker never being matched again (one pass over the original text);
//   * short secrets (under 8 characters) withhold the whole payload;
//   * withheld property names are masked;
//   * sub-workflow children: their own asset snapshots are merged (recursive, bounded depth and count, fail closed);
//   * URL query removal for a backslash-escaped question mark, an escaped scheme separator and escaped ampersand;
//   * RedactingWorkflowRunReader: run output and input masked, list rows carry no output, fail closed with a withheld flag.

using System.Text.Json;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>The review fixes for secret masking, without a database.</summary>
public sealed class RunSecretMaskingRevisionTests
{
    private const string Secret = "s3cr3t-VALUE-9f2a";
    private const string Marker = IRunSecretMasker.Marker;
    private static readonly TenantId Tenant = new(Guid.NewGuid());

    private static RunSecretMasker Masker(params string[] secrets) => new(secrets, failedClosed: false, NullLogger.Instance);

    // ------------------------------------------------------------------ escape variants

    /// <summary>A value with a quote, a slash, a space, a plus and a non-ASCII letter.</summary>
    private const string Tricky = "ab\"cd/ef gh+ä9";

    /// <summary>Every form a value can take in text is masked, whatever the case of its hex digits.</summary>
    [Theory]
    [InlineData("ab\"cd/ef gh+ä9")]
    [InlineData("ab\\\"cd/ef gh+ä9")]
    [InlineData("ab\\\"cd\\/ef gh+ä9")]
    [InlineData("ab\\u0022cd/ef gh\\u002B\\u00E49")]
    [InlineData("ab\\u0022cd/ef gh\\u002b\\u00e49")]
    [InlineData("ab\\u0022cd\\/ef gh\\u002B\\u00E49")]
    [InlineData("ab%22cd%2Fef%20gh%2B%C3%A49")]
    [InlineData("ab%22cd%2fef%20gh%2b%c3%a49")]
    [InlineData("ab%22cd%2Fef+gh%2B%C3%A49")]
    [InlineData("ab%22cd%2fef+gh%2b%c3%a49")]
    public void Mask_ReplacesEveryEscapeVariant_CaseInsensitively(string form) =>
        Assert.Equal($"pre {Marker} post", Masker(Tricky).Mask($"pre {form} post"));

    /// <summary>Matching is case-insensitive for the raw value too (over-masking errs safe).</summary>
    [Fact]
    public void Mask_MatchesTheRawValueCaseInsensitively() =>
        Assert.Equal($"x {Marker} y", Masker(Secret).Mask($"x {Secret.ToUpperInvariant()} y"));

    // ------------------------------------------------------------------ overlap and re-matching

    /// <summary>Overlapping secrets in one text are merged into one marker and leave no fragment.</summary>
    [Fact]
    public void Mask_OverlappingSecrets_LeaveNoFragment()
    {
        var masker = Masker("abcdefgh", "xyzabcde");
        var result = masker.Mask("xyzabcdefgh");
        Assert.Equal(Marker, result);
        Assert.DoesNotContain("xyz", result);
        Assert.Equal($"a {Marker} b", Masker("abcdefgh", "xyzabcde").Mask("a xyzabcdefgh b"));
    }

    /// <summary>Adjacent matches merge, and a secret that is a word of the marker is never matched inside the marker.</summary>
    [Fact]
    public void Mask_MarkerIsNeverMatchedAgain_AndAdjacentMatchesMerge()
    {
        Assert.Equal($"{Marker} and {Marker}", Masker("withheld").Mask("withheld and withheld"));
        Assert.Equal(Marker, Masker("aaaaaaaa", "bbbbbbbb").Mask("aaaaaaaabbbbbbbb"));
        Assert.Equal($"{{\"k\":\"{Marker}\"}}", Masker("withheld").Mask("{\"k\":\"withheld\"}"));
    }

    // ------------------------------------------------------------------ short secrets

    /// <summary>A secret value shorter than 8 characters withholds the whole payload instead of masking by character.</summary>
    [Theory]
    [InlineData("a")]
    [InlineData("1234567")]
    public void ShortSecret_WithholdsEveryNonEmptyPayload(string shortSecret)
    {
        var masker = Masker(Secret, shortSecret);
        Assert.False(masker.IsInert);
        Assert.Null(masker.Mask("anything at all"));
        Assert.Null(masker.Mask("{\"a\":1}"));
        Assert.Equal(string.Empty, masker.Mask(string.Empty));
        Assert.Null(Masker(shortSecret).Mask("hello"));
    }

    /// <summary>Exactly 8 characters is masked normally, and empty values are still ignored.</summary>
    [Fact]
    public void EightCharacterSecret_IsMaskedNormally() =>
        Assert.Equal($"is {Marker} ok", Masker("12345678", string.Empty).Mask("is 12345678 ok"));

    /// <summary>The factory withholds when a run's secret set has a short value (an old run), and masks when all are long.</summary>
    [Fact]
    public async Task Factory_ShortSnapshotSecret_WithholdsEverything()
    {
        var reader = new FakeSecretAssetNameReader();
        var shortRun = await Factory(reader).CreateAsync(Lookup("Tok", "short", true), Tenant);
        Assert.Null(shortRun.Mask("{\"ok\":true}"));

        var mixed = await Factory(reader).CreateAsync(Lookup(("Tok", Secret, true), ("Pin", "1234", true)), Tenant);
        Assert.Null(mixed.Mask("{\"ok\":true}"));

        var fine = await Factory(reader).CreateAsync(Lookup("Tok", Secret, true), Tenant);
        Assert.Equal($"x {Marker}", fine.Mask($"x {Secret}"));
    }

    // ------------------------------------------------------------------ withheld property names

    /// <summary>A property name that itself contains the secret is masked in the withheld list.</summary>
    [Fact]
    public void FindWithheldProperties_NamesAreMasked()
    {
        var masker = Masker(Secret);
        var input = JsonSerializer.Serialize(new { properties = new Dictionary<string, string> { ["Key"] = Secret, ["x-" + Secret] = Secret, ["Plain"] = "hello" } });

        var names = masker.FindWithheldProperties(input);

        Assert.Equal(new[] { "Key", $"x-{Marker}" }, names);
        Assert.DoesNotContain(Secret, string.Join("|", names));
    }

    // ------------------------------------------------------------------ sub-workflow children

    private static RunSecretMaskerFactory Factory(FakeSecretAssetNameReader reader, FakeRunTraceSource? trace = null) =>
        new(reader, trace ?? new FakeRunTraceSource(), NullLogger<RunSecretMaskerFactory>.Instance);

    private static string LookupResult(params (string Name, string Value, bool IsSecret)[] assets)
    {
        var entries = string.Join(",", assets.Select(a =>
            JsonSerializer.Serialize(a.Name) + ":{\"Kind\":0,\"ValueJson\":" + JsonSerializer.Serialize(JsonSerializer.Serialize(a.Value)) + ",\"IsSecret\":" + (a.IsSecret ? "true" : "false") + "}"));
        return "{\"Assets\":{" + entries + "}}";
    }

    /// <summary>A history with the ExecutionStarted event, the asset lookup and one SubOrchestrationInstanceCreated per child, with the empty InstanceId the real engine records. The child ids only set how many events there are; the listing comes from the trace source's Instances.</summary>
    private static string Lookup(string name, string value, bool isSecret) => Lookup((name, value, isSecret));

    private static string Lookup(params (string Name, string Value, bool IsSecret)[] assets) => HistoryOf("run", assets, Array.Empty<string>());

    private static string HistoryOf(string instanceId, (string Name, string Value, bool IsSecret)[]? assets, IEnumerable<string> childIds)
    {
        var events = new List<object>
        {
            new Dictionary<string, object?> { ["EventType"] = 0, ["EventId"] = -1, ["OrchestrationInstance"] = new Dictionary<string, object?> { ["InstanceId"] = instanceId, ["ExecutionId"] = "e" } },
        };
        if (assets is { Length: > 0 })
        {
            events.Add(new Dictionary<string, object?> { ["EventType"] = 4, ["EventId"] = 0, ["Name"] = "X.ResolveAssetsActivity" });
            events.Add(new Dictionary<string, object?> { ["EventType"] = 5, ["TaskScheduledId"] = 0, ["Result"] = LookupResult(assets) });
        }

        var id = 10;
        foreach (var child in childIds)
        {
            events.Add(new Dictionary<string, object?> { ["EventType"] = 7, ["EventId"] = id++, ["Name"] = "AgentPlatform.WorkflowRun", ["InstanceId"] = string.Empty });
        }

        return JsonSerializer.Serialize(events);
    }

    /// <summary>A secret bound only by a child workflow is masked in the parent's payloads.</summary>
    [Fact]
    public async Task Children_SnapshotOfAChildIsMerged()
    {
        var trace = new FakeRunTraceSource();
        trace.Instances["run:w1"] = HistoryOf("run:w1", new[] { ("ChildKey", Secret, true) }, Array.Empty<string>());
        var parent = HistoryOf("run", null, new[] { "run:w1" });

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(parent, Tenant);

        Assert.Equal($"echo {Marker}", masker.Mask($"echo {Secret}"));
        Assert.Equal(1, trace.InstanceReads);
    }

    /// <summary>A child's secret is also masked when its name is flagged secret only now, and a grandchild is reached.</summary>
    [Fact]
    public async Task Children_GrandchildAndCurrentFlagAreHonoured()
    {
        var trace = new FakeRunTraceSource();
        trace.Instances["run:w1"] = HistoryOf("run:w1", null, new[] { "run:w1:w1" });
        trace.Instances["run:w1:w1"] = HistoryOf("run:w1:w1", new[] { ("Deep", Secret, false) }, Array.Empty<string>());
        var reader = new FakeSecretAssetNameReader();
        reader.SecretNames.Add("Deep");

        var masker = await Factory(reader, trace).CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant);

        Assert.Equal($"x {Marker}", masker.Mask($"x {Secret}"));
    }

    /// <summary>A plain child asset that is not secret anywhere stays visible.</summary>
    [Fact]
    public async Task Children_PlainAssetsStayVisible()
    {
        var trace = new FakeRunTraceSource();
        trace.Instances["run:w1"] = HistoryOf("run:w1", new[] { ("Plain", "visible-value", false) }, Array.Empty<string>());

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant);

        Assert.True(masker.IsInert);
    }

    /// <summary>A child history that cannot be read fails closed.</summary>
    [Fact]
    public async Task Children_UnreadableChildHistory_FailsClosed()
    {
        var trace = new FakeRunTraceSource();
        trace.FailingInstances.Add("run:w1");
        trace.Children["run"] = new List<string> { "run:w1" };

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant);

        Assert.Null(masker.Mask("{\"ok\":true}"));
    }

    /// <summary>A child whose recorded asset result is malformed fails closed.</summary>
    [Fact]
    public async Task Children_MalformedChildSnapshot_FailsClosed()
    {
        var trace = new FakeRunTraceSource();
        var broken = new List<object>
        {
            new Dictionary<string, object?> { ["EventType"] = 0, ["EventId"] = -1, ["OrchestrationInstance"] = new Dictionary<string, object?> { ["InstanceId"] = "run:w1", ["ExecutionId"] = "e" } },
            new Dictionary<string, object?> { ["EventType"] = 4, ["EventId"] = 0, ["Name"] = "X.ResolveAssetsActivity" },
            new Dictionary<string, object?> { ["EventType"] = 5, ["TaskScheduledId"] = 0, ["Result"] = "{\"Assets\":5}" },
        };
        trace.Instances["run:w1"] = JsonSerializer.Serialize(broken);

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant);

        Assert.Null(masker.Mask("{\"ok\":true}"));
    }

    /// <summary>A child id that is not under the parent's instance id is never read and fails closed; so does a parent whose id is unknown.</summary>
    [Fact]
    public async Task Children_ForeignOrUnidentifiableChild_FailsClosed()
    {
        var trace = new FakeRunTraceSource();
        trace.Instances["another-run"] = HistoryOf("another-run", new[] { ("K", Secret, true) }, Array.Empty<string>());
        trace.Children["run"] = new List<string> { "another-run" };

        var foreign = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, new[] { "another-run" }), Tenant);
        Assert.Null(foreign.Mask("{\"ok\":true}"));
        Assert.Equal(0, trace.InstanceReads);

        var noParent = "[{\"EventType\":7,\"EventId\":1,\"InstanceId\":\"\"}]";
        var unknown = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(noParent, Tenant);
        Assert.Null(unknown.Mask("{\"ok\":true}"));
    }

    /// <summary>Five levels of children are read; a sixth level fails closed.</summary>
    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public async Task Children_DepthIsBounded(int levels, bool failsClosed)
    {
        var trace = new FakeRunTraceSource();
        var id = "run";
        for (var level = 1; level <= levels; level++)
        {
            var childId = id + ":w1";
            var isLast = level == levels;
            trace.Instances[childId] = HistoryOf(childId, isLast ? new[] { ("Deep", Secret, true) } : null, isLast ? Array.Empty<string>() : new[] { childId + ":w1" });
            id = childId;
        }

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant);

        if (failsClosed)
        {
            Assert.Null(masker.Mask("{\"ok\":true}"));
        }
        else
        {
            Assert.Equal($"x {Marker}", masker.Mask($"x {Secret}"));
        }
    }

    /// <summary>One hundred children are read; a hundred and first fails closed.</summary>
    [Theory]
    [InlineData(100, false)]
    [InlineData(101, true)]
    public async Task Children_CountIsBounded(int count, bool failsClosed)
    {
        var trace = new FakeRunTraceSource();
        var ids = Enumerable.Range(1, count).Select(i => $"run:w{i}").ToList();
        trace.Children["run"] = ids;

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, ids), Tenant);

        Assert.Equal(failsClosed, masker.Mask("{\"ok\":true}") is null);
        Assert.Equal(failsClosed ? 0 : count, trace.InstanceReads);
    }

    /// <summary>The parser reads the history's own instance id and whether children were created; the engine's empty child InstanceId is the normal shape and is not an error.</summary>
    [Fact]
    public void ChildParser_ReadsOwnIdAndPresenceOfChildren()
    {
        var read = RunHistoryParser.ExtractChildInstances(HistoryOf("run", null, new[] { "run:w1", "run:w2" }));
        Assert.Equal("run", read.InstanceId);
        Assert.True(read.HasChildren);

        Assert.True(RunHistoryParser.ExtractChildInstances("[{\"EventType\":7,\"EventId\":1,\"InstanceId\":\"\"}]").HasChildren);
        Assert.False(RunHistoryParser.ExtractChildInstances(HistoryOf("run", null, Array.Empty<string>())).HasChildren);
        Assert.False(RunHistoryParser.ExtractChildInstances(null).HasChildren);
        Assert.False(RunHistoryParser.ExtractChildInstances("not json").HasChildren);
    }

    /// <summary>A child history whose own ExecutionStarted id is not the id requested fails closed (the engine returned the wrong instance).</summary>
    [Fact]
    public async Task Children_HistoryOfAnotherInstance_FailsClosed()
    {
        var trace = new FakeRunTraceSource();
        trace.Instances["run:w1"] = HistoryOf("run:w9", new[] { ("K", Secret, true) }, Array.Empty<string>());

        var masker = await Factory(new FakeSecretAssetNameReader(), trace).CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant);

        Assert.Null(masker.Mask("{\"ok\":true}"));
    }

    /// <summary>A trace source that cannot list children (the interface default) fails closed for a run that started sub-workflows, and costs nothing for one that did not.</summary>
    [Fact]
    public async Task Children_SourceThatCannotListChildren_FailsClosed_OnlyWhenThereAreChildren()
    {
        var factory = new RunSecretMaskerFactory(new FakeSecretAssetNameReader(), new NoChildListingSource(), NullLogger<RunSecretMaskerFactory>.Instance);

        Assert.Null((await factory.CreateAsync(HistoryOf("run", null, new[] { "run:w1" }), Tenant)).Mask("{\"ok\":true}"));
        Assert.True((await factory.CreateAsync(HistoryOf("run", null, Array.Empty<string>()), Tenant)).IsInert);
    }

    private sealed class NoChildListingSource : IRunTraceSource
    {
        public Task<AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace(null, null));
    }

    /// <summary>Two reads of the same history through one factory (one request) build the masker once: one child listing, one child read.</summary>
    [Fact]
    public async Task Factory_SameHistoryTwice_BuildsOnce()
    {
        var trace = new FakeRunTraceSource();
        trace.Instances["run:w1"] = HistoryOf("run:w1", new[] { ("ChildKey", Secret, true) }, Array.Empty<string>());
        var factory = Factory(new FakeSecretAssetNameReader(), trace);
        var parent = HistoryOf("run", null, new[] { "run:w1" });

        var first = await factory.CreateAsync(parent, Tenant);
        var second = await factory.CreateAsync(parent, Tenant);

        Assert.Same(first, second);
        Assert.Equal(1, trace.ChildListings);
        Assert.Equal(1, trace.InstanceReads);
        Assert.NotSame(first, await factory.CreateAsync(parent, new TenantId(Guid.NewGuid())));
    }

    // ------------------------------------------------------------------ revision 2: more percent forms, \u003f, inputWithheld

    /// <summary>The JavaScript encodeURIComponent form (leaves !'()* bare) and the Python quote form (leaves "/" bare) are masked, with "+" or "%20" for spaces.</summary>
    [Theory]
    [InlineData("ab!cd'ef(gh)ij*kl mn", "ab!cd'ef(gh)ij*kl mn")]
    [InlineData("ab!cd'ef(gh)ij*kl mn", "ab!cd'ef(gh)ij*kl+mn")]
    [InlineData("ab!cd'ef(gh)ij*kl mn", "ab%21cd%27ef%28gh%29ij%2Akl%20mn")]
    [InlineData("a/b!c d-xy", "a/b!c d-xy")]
    [InlineData("a/b!c d-xy", "a/b%21c%20d-xy")]
    [InlineData("a/b!c d-xy", "a%2Fb%21c+d-xy")]
    public void Mask_JavaScriptAndPythonPercentForms(string secret, string text) =>
        Assert.Equal($"x {Marker} y", Masker(secret).Mask($"x {text} y"));

    /// <summary>The exact output of the two common encoders for one value is masked.</summary>
    [Fact]
    public void Mask_EncoderOutputs_AreMasked()
    {
        const string value = "p@ss!w(o)rd*'/x y";
        var javaScript = Uri.EscapeDataString(value).Replace("%21", "!").Replace("%27", "'").Replace("%28", "(").Replace("%29", ")").Replace("%2A", "*");
        var python = Uri.EscapeDataString(value).Replace("%2F", "/");
        var masker = Masker(value);

        Assert.Equal($"q={Marker}", masker.Mask($"q={javaScript}"));
        Assert.Equal($"q={Marker}", masker.Mask($"q={python}"));
        Assert.Equal($"q={Marker}", masker.Mask($"q={python.Replace("%20", "+")}"));
    }

    /// <summary>An escaped question mark written as the JSON escape for U+003F starts the query in either hex case (and the escape for the hash starts the fragment).</summary>
    [Theory]
    [InlineData("https://h/p", "u003f", "sig=abc", "https://h/p?[query removed]")]
    [InlineData("https://h/p", "u003F", "sig=abc", "https://h/p?[query removed]")]
    [InlineData("see https://h/p", "u003f", "sig=abc now", "see https://h/p?[query removed] now")]
    [InlineData("https://h", "u003f", "sig=abc", "https://h?[query removed]")]
    [InlineData("https://h/p", "u0023", "frag", "https://h/p?[query removed]")]
    public void Url_EscapedQuestionMarkInUnicodeForm_StartsTheQuery(string before, string escape, string after, string expected)
    {
        var input = before + ((char)92) + escape + after;
        Assert.Equal(expected, RunUrlQueryRemover.Strip(input));
        Assert.Equal(expected, RunUrlQueryRemover.Strip(RunUrlQueryRemover.Strip(input)));
    }

    /// <summary>When the masker fails closed, the input is withheld and flagged, like the output; a run with no input is not flagged.</summary>
    [Fact]
    public async Task Reader_FailClosed_WithholdsTheInput_AndFlagsIt()
    {
        var lookupFails = new FakeSecretAssetNameReader { Throw = new InvalidOperationException("db down") };
        var trace = new FakeRunTraceSource { Trace = new AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace(Lookup("Tok", Secret, false), null) };

        var withInput = await Reader(new FakeWorkflowRunReader { ResultSummary = Run(null, $"{{\"echo\":\"{Secret}\"}}") }, trace, lookupFails).GetAsync(RunId.New(), Tenant);
        Assert.Null(withInput.Details!.InputPayloadJson);
        Assert.True(withInput.InputWithheld);
        Assert.False(withInput.OutputWithheld);

        var noInput = await Reader(new FakeWorkflowRunReader { ResultSummary = Run("{\"ok\":true}") }, trace, lookupFails).GetAsync(RunId.New(), Tenant);
        Assert.False(noInput.InputWithheld);

        var healthy = await Reader(new FakeWorkflowRunReader { ResultSummary = Run(null, $"{{\"echo\":\"{Secret}\"}}") }, new FakeRunTraceSource { Trace = new AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace(Lookup("Tok", Secret, true), null) }, new FakeSecretAssetNameReader()).GetAsync(RunId.New(), Tenant);
        Assert.False(healthy.InputWithheld);
        Assert.DoesNotContain(Secret, healthy.Details!.InputPayloadJson);
    }

    // ------------------------------------------------------------------ URL query removal

    /// <summary>Escaped question marks, escaped scheme separators and escaped ampersands cannot hide a query.</summary>
    [Theory]
    [InlineData("https://host/p\\?sig=abc", "https://host/p\\?[query removed]")]
    [InlineData("https:\\/\\/host\\/p?sig=abc", "https:\\/\\/host\\/p?[query removed]")]
    [InlineData("https:\\/\\/host\\/p\\?sig=abc", "https:\\/\\/host\\/p\\?[query removed]")]
    [InlineData("see https://h/p?a=1\\u0026sig=abc now", "see https://h/p?[query removed] now")]
    [InlineData("{\\\"u\\\":\\\"https://h/p?x=1\\\"}", "{\\\"u\\\":\\\"https://h/p?[query removed]\\\"}")]
    [InlineData("line one https://h/p?x=1\\nline two", "line one https://h/p?[query removed]\\nline two")]
    public void Url_EscapedForms_AreCleaned(string input, string expected)
    {
        Assert.Equal(expected, RunUrlQueryRemover.Strip(input));
        Assert.Equal(expected, RunUrlQueryRemover.Strip(RunUrlQueryRemover.Strip(input)));
    }

    // ------------------------------------------------------------------ the run reader

    private static RunPayloadRedactor Redactor() =>
        new(new ObservabilityRunTextRedactionFilterAdapter(new DefaultRedactionFilter()), NullLogger<RunPayloadRedactor>.Instance);

    private static RunSummary Run(string? output, string? input = null) => new(
        RunId.New(), RunStatus.Completed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, output,
        new RunDetails(Guid.NewGuid(), "wf", 1, null, null, "Manual", null, false, null, input));

    private static RedactingWorkflowRunReader Reader(FakeWorkflowRunReader inner, FakeRunTraceSource trace, FakeSecretAssetNameReader names) =>
        new(inner, Redactor(), trace, Factory(names, trace));

    /// <summary>The run output and input are masked (and URL queries removed), the withheld flag stays false.</summary>
    [Fact]
    public async Task Reader_MasksRunOutputAndInput()
    {
        var output = JsonSerializer.Serialize(new { Final = $"server saw {Secret}", url = "https://cb.example.test/h?token=ZZZ" });
        var inner = new FakeWorkflowRunReader { ResultSummary = Run(output, $"{{\"echo\":\"{Secret}\"}}") };
        var trace = new FakeRunTraceSource { Trace = new AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace(Lookup("Tok", Secret, true), null) };

        var run = await Reader(inner, trace, new FakeSecretAssetNameReader()).GetAsync(RunId.New(), Tenant);

        Assert.DoesNotContain(Secret, run.OutputPayloadJson);
        Assert.DoesNotContain(Secret, run.Details!.InputPayloadJson);
        Assert.Contains($"server saw {Marker}", run.OutputPayloadJson);
        Assert.Contains("https://cb.example.test/h?[query removed]", run.OutputPayloadJson);
        Assert.DoesNotContain("ZZZ", run.OutputPayloadJson);
        Assert.False(run.OutputWithheld);
    }

    /// <summary>A name lookup failure, an unreadable history or a failing trace source withholds the output and says so.</summary>
    [Fact]
    public async Task Reader_FailClosed_WithholdsTheOutput()
    {
        var output = JsonSerializer.Serialize(new { Final = $"server saw {Secret}" });

        var lookupFails = new FakeSecretAssetNameReader { Throw = new InvalidOperationException("db down") };
        var inner = new FakeWorkflowRunReader { ResultSummary = Run(output) };
        var trace = new FakeRunTraceSource { Trace = new AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace(Lookup("Tok", Secret, false), null) };
        var first = await Reader(inner, trace, lookupFails).GetAsync(RunId.New(), Tenant);
        Assert.Null(first.OutputPayloadJson);
        Assert.True(first.OutputWithheld);

        var broken = new FakeRunTraceSource { Trace = new AgentPlatform.WebApiGateway.Application.Interfaces.RunTrace(
            "[{\"EventType\":4,\"EventId\":0,\"Name\":\"X.ResolveAssetsActivity\"},{\"EventType\":5,\"TaskScheduledId\":0,\"Result\":\"{\\\"Assets\\\":5}\"}]", null) };
        var second = await Reader(inner, broken, new FakeSecretAssetNameReader()).GetAsync(RunId.New(), Tenant);
        Assert.Null(second.OutputPayloadJson);
        Assert.True(second.OutputWithheld);

        var unreachable = new FakeRunTraceSource { ThrowOnRun = new InvalidOperationException("engine down") };
        var third = await Reader(inner, unreachable, new FakeSecretAssetNameReader()).GetAsync(RunId.New(), Tenant);
        Assert.Null(third.OutputPayloadJson);
        Assert.True(third.OutputWithheld);
    }

    /// <summary>A run with no output and no input makes no history read and is returned as is.</summary>
    [Fact]
    public async Task Reader_NothingToProtect_MakesNoHistoryRead()
    {
        var inner = new FakeWorkflowRunReader { ResultSummary = Run(null) };
        var trace = new FakeRunTraceSource { ThrowOnRun = new InvalidOperationException("must not be read") };

        var run = await Reader(inner, trace, new FakeSecretAssetNameReader()).GetAsync(RunId.New(), Tenant);

        Assert.Null(run.OutputPayloadJson);
        Assert.False(run.OutputWithheld);
    }

    /// <summary>List rows never carry an output, even if the inner reader supplied one, and read no history.</summary>
    [Fact]
    public async Task Reader_ListRows_CarryNoOutput_AndReadNoHistory()
    {
        var inner = new FakeWorkflowRunReader { ListResult = new[] { Run($"{{\"x\":\"{Secret}\"}}"), Run(null) } };
        var trace = new FakeRunTraceSource { ThrowOnRun = new InvalidOperationException("must not be read") };

        var rows = await Reader(inner, trace, new FakeSecretAssetNameReader()).ListAsync(Tenant, new RunListFilter(), 20, 0);

        Assert.All(rows, r => Assert.Null(r.OutputPayloadJson));
    }
}
