// File: BindingParseCacheTests.cs
// build-scale-baseline item 3: the per-resolution parse cache for bindings. Proves (1) results are identical to what an independent, uncached computation gives (a 64-reference Calculate
// step, a 200-item For Each body, a 200-row bulk queue step), (2) each node output is parsed once per resolution however many references read it, (3) every document is disposed, and
// (4) nothing is shared between calls (two resolutions never see each other's documents, and a call with no cache supplied leaves nothing behind).
// MEASUREMENT: ScaleBaselineTimings prints Stopwatch timings for the two reference workloads through the public API only, so the same test also runs unchanged on the pre-change code.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentRunner.Application.Bindings;
using Xunit;
using Xunit.Abstractions;

/// <summary>Tests for <see cref="BindingParseCache"/> and the resolvers that use it.</summary>
public sealed class BindingParseCacheTests
{
    private readonly ITestOutputHelper _output;

    /// <summary>Creates the test class.</summary>
    /// <param name="output">Test output, used by the timing test.</param>
    public BindingParseCacheTests(ITestOutputHelper output) => _output = output;

    /// <summary>A node output of <paramref name="rows"/> rows, each { sku, amount, note }.</summary>
    private static string BigOutput(int rows)
    {
        var builder = new StringBuilder("{\"items\":[");
        for (var i = 0; i < rows; i++)
        {
            builder.Append(i == 0 ? string.Empty : ",").Append("{\"sku\":\"SKU-").Append(i).Append("\",\"amount\":").Append(i * 3 + 1).Append(",\"note\":\"line ").Append(i).Append("\"}");
        }

        return builder.Append("],\"total\":42}").ToString();
    }

    /// <summary>A scope holding the given node outputs.</summary>
    private static BindingScope Scope(IEnumerable<(string Id, string Json)> outputs, string? input = null, LoopFrame? loop = null) => new(
        input,
        outputs.ToDictionary(o => o.Id, o => BindingResolver.Retain(o.Json), StringComparer.Ordinal),
        new Dictionary<string, AssetBindingValue>(),
        loop);

    /// <summary>The Calculate "Values" text with <paramref name="count"/> different references into the output of node "po".</summary>
    private static string CalculateLines(int count) =>
        string.Join("\n", Enumerable.Range(0, count).Select(i => $"v{i} = {{{{nodes.po.output.items[{i}].amount}}}}"));

    // ------------------------------------------------------------------ cache itself

    /// <summary>The same string instance is parsed once; equal text inside a string value is parsed once.</summary>
    [Fact]
    public void Cache_ParsesEachDistinctTextOnce()
    {
        using var cache = new BindingParseCache();
        var root = "{\"a\":1}";

        var first = cache.ParseRoot(root);
        var second = cache.ParseRoot(root);
        var inner1 = cache.ParseContent(new string("[1,2]".ToCharArray()));
        var inner2 = cache.ParseContent(new string("[1,2]".ToCharArray()));

        Assert.Equal(first.GetRawText(), second.GetRawText());
        Assert.Equal(2, inner1.GetArrayLength());
        Assert.Equal(inner1.GetRawText(), inner2.GetRawText());
        Assert.Equal(2, cache.ParseCount);
        Assert.Equal(2, cache.DocumentCount);
    }

    /// <summary>A plain (non-JSON) output is wrapped as a JSON string, exactly as the resolver always did.</summary>
    [Fact]
    public void Cache_WrapsNonJsonRootAsAString()
    {
        using var cache = new BindingParseCache();

        var element = cache.ParseRoot("just text");

        Assert.Equal(JsonValueKind.String, element.ValueKind);
        Assert.Equal("just text", element.GetString());
    }

    /// <summary>Disposal releases every document: reading a cached element afterwards fails, and the cache refuses further use.</summary>
    [Fact]
    public void Cache_DisposesEveryDocument()
    {
        var cache = new BindingParseCache();
        var root = cache.ParseRoot("{\"a\":1}");
        var inner = cache.ParseContent("[1]");

        cache.Dispose();
        cache.Dispose();

        Assert.Throws<ObjectDisposedException>(() => root.GetRawText());
        Assert.Throws<ObjectDisposedException>(() => inner.GetRawText());
        Assert.Equal(0, cache.DocumentCount);
        Assert.Throws<ObjectDisposedException>(() => cache.ParseRoot("{}"));
    }

    /// <summary>Two caches share nothing: a second resolution parses again rather than reading the first one's documents.</summary>
    [Fact]
    public void Caches_ShareNothing()
    {
        var text = BigOutput(10);
        var scope = Scope(new[] { ("po", text) });
        using var one = new BindingParseCache();
        using var two = new BindingParseCache();

        Assert.True(BindingResolver.TryResolveText("{{nodes.po.output.total}}", scope, encode: null, out var a, out _, one));
        Assert.True(BindingResolver.TryResolveText("{{nodes.po.output.total}}", scope, encode: null, out var b, out _, two));

        Assert.Equal(a, b);
        Assert.Equal(1, one.ParseCount);
        Assert.Equal(1, two.ParseCount);
    }

    // ------------------------------------------------------------------ resolvers

    /// <summary>Many references in one text read the output once, and the text is the same as an independent computation.</summary>
    [Fact]
    public void ResolveText_ManyReferences_ParseOnce_AndMatchAnIndependentResult()
    {
        var output = BigOutput(100);
        var scope = Scope(new[] { ("po", output) });
        var template = string.Join(",", Enumerable.Range(0, 50).Select(i => $"{{{{nodes.po.output.items[{i}].sku}}}}"));
        using var cache = new BindingParseCache();

        Assert.True(BindingResolver.TryResolveText(template, scope, encode: null, out var text, out var error, cache), error);

        Assert.Equal(string.Join(",", Enumerable.Range(0, 50).Select(i => $"SKU-{i}")), text);
        Assert.Equal(1, cache.ParseCount);
        Assert.Equal(1, cache.DocumentCount);
        Assert.True(BindingResolver.TryResolveText(template, scope, out var uncached, out _), error);
        Assert.Equal(text, uncached);
    }

    /// <summary>JSON inside a string field (an HTTP body) is parsed once however many references walk into it.</summary>
    [Fact]
    public void ResolveText_JsonInsideAString_IsParsedOnce()
    {
        var inner = JsonSerializer.Serialize(new { rate = 1.25, currency = "EUR" });
        var scope = Scope(new[] { ("fetch", JsonSerializer.Serialize(new { body = inner })) });
        using var cache = new BindingParseCache();

        Assert.True(BindingResolver.TryResolveText("{{nodes.fetch.output.body.rate}} {{nodes.fetch.output.body.currency}} {{nodes.fetch.output.body.rate}}", scope, encode: null, out var text, out var error, cache), error);

        Assert.Equal("1.25 EUR 1.25", text);
        Assert.Equal(2, cache.ParseCount);
    }

    /// <summary>Errors read exactly as before (the failing reference and path are named).</summary>
    [Fact]
    public void ResolveText_Errors_AreUnchanged()
    {
        var scope = Scope(new[] { ("po", BigOutput(3)) });
        using var cache = new BindingParseCache();

        Assert.False(BindingResolver.TryResolveText("{{nodes.po.output.items[9].amount}}", scope, encode: null, out _, out var error, cache));
        Assert.Contains("has no element [9]", error, StringComparison.Ordinal);
        Assert.False(BindingResolver.TryResolveText("{{nodes.po.output.nope}}", scope, encode: null, out _, out error, cache));
        Assert.Contains("has no property 'nope'", error, StringComparison.Ordinal);
    }

    /// <summary>A 64-reference Calculate step parses its output once and resolves the same values an independent computation gives; the cache is gone afterwards.</summary>
    [Fact]
    public void Calculate_64References_ParseOnce_AndMatchAnIndependentResult()
    {
        var scope = Scope(new[] { ("po", BigOutput(500)) });
        var values = CalculateLines(64);
        using var cache = new BindingParseCache();

        Assert.True(CalculateBindings.TryResolve(values, scope, out var resolved, cache));
        Assert.True(CalculateBindings.TryResolve(values, scope, out var withoutSuppliedCache));

        Assert.Equal(1, cache.ParseCount);
        Assert.Equal(resolved, withoutSuppliedCache);
        var expected = new JsonObject();
        for (var i = 0; i < 64; i++)
        {
            expected[$"nodes.po.output.items[{i}].amount"] = new JsonObject { ["v"] = i * 3 + 1 };
        }

        Assert.Equal(expected.ToJsonString(), resolved);
    }

    /// <summary>The node-level resolver (what the orchestrator calls) gives the same Calculate properties on every call.</summary>
    [Fact]
    public void TryResolveForNode_Calculate_IsRepeatable()
    {
        var scope = Scope(new[] { ("po", BigOutput(200)) });
        var properties = new Dictionary<string, string> { ["Values"] = CalculateLines(64) };

        Assert.True(NodeBindings.TryResolveForNode(CalculateBindings.NodeType, properties, scope, out var first, out _, out var error), error);
        Assert.True(NodeBindings.TryResolveForNode(CalculateBindings.NodeType, properties, scope, out var second, out _, out error), error);

        Assert.Equal(first["ValuesResolved"], second["ValuesResolved"]);
    }

    /// <summary>A 200-item For Each body: every iteration resolves its own item and the shared output, with the same values as an independent computation.</summary>
    [Fact]
    public void ForEach_200Items_ResolveEachIteration_AndMatchAnIndependentResult()
    {
        var output = BigOutput(300);
        var properties = new Dictionary<string, string> { ["Url"] = "https://x.test/{{item.id}}/{{nodes.po.output.items[5].sku}}/{{nodes.po.output.items[7].sku}}/{{index}}/{{count}}" };

        for (var i = 0; i < 200; i++)
        {
            var scope = Scope(new[] { ("po", output) }, loop: new LoopFrame($"{{\"id\":{i}}}", i, 200));
            Assert.True(NodeBindings.TryResolveForNode("toolkit.http", properties, scope, out var resolved, out _, out var error), error);
            Assert.Equal($"https://x.test/{i}/SKU-5/SKU-7/{i}/200", resolved["Url"]);
        }
    }

    /// <summary>A 200-row bulk queue step shares one cache across its rows: the output is parsed once, and each row's item once.</summary>
    [Fact]
    public void BulkQueue_200Rows_ShareOneCache()
    {
        var rows = new JsonArray();
        for (var i = 0; i < 200; i++)
        {
            rows.Add(new JsonObject { ["id"] = i });
        }

        var scope = Scope(new[] { ("po", BigOutput(50)), ("rows", new JsonObject { ["list"] = rows }.ToJsonString()) });
        var properties = new Dictionary<string, string>
        {
            ["Rows"] = "{{nodes.rows.output.list}}",
            ["Content"] = "{\"id\":\"{{item.id}}\",\"sku\":\"{{nodes.po.output.items[1].sku}}\",\"total\":\"{{nodes.po.output.total}}\"}",
            ["Reference"] = "{{nodes.po.output.items[2].sku}}-{{item.id}}",
        };
        using var cache = new BindingParseCache();

        var resolved = QueueBulkBinding.Resolve(properties, scope, cache);

        var items = JsonNode.Parse(resolved)!["items"]!.AsArray();
        Assert.Equal(200, items.Count);
        Assert.Equal("SKU-2-199", (string?)items[199]!["reference"]);
        Assert.Equal("SKU-1", (string?)items[3]!["content"]!["sku"]);
        // The rows list, the po output, and one item per row. Without the shared cache the po output alone was parsed 3 times for every row.
        Assert.Equal(2 + 200, cache.ParseCount);
        Assert.Equal(resolved, QueueBulkBinding.Resolve(properties, scope));
    }

    // ------------------------------------------------------------------ measurement

    /// <summary>Prints timings for a 64-reference Calculate step and a 200-item For Each (public API only, so it runs unchanged on the pre-change code). Asserts only that both finish.</summary>
    [Fact]
    public void ScaleBaselineTimings()
    {
        var scope = Scope(new[] { ("po", BigOutput(3500)) });
        var properties = new Dictionary<string, string> { ["Values"] = CalculateLines(64) };
        var forEachOutput = BigOutput(1500);
        var bodyProperties = new Dictionary<string, string>
        {
            ["Url"] = "https://x.test/{{item.id}}/{{nodes.po.output.items[5].sku}}/{{nodes.po.output.items[7].sku}}/{{nodes.po.output.total}}",
            ["Body"] = "{{nodes.po.output.items[9].note}}",
        };

        // Warm up (JIT) so the numbers measure resolution, not first-call compilation.
        NodeBindings.TryResolveForNode(CalculateBindings.NodeType, properties, scope, out _, out _, out _);

        const int repeats = 20;
        var calculate = new Stopwatch();
        var calculateAllocated = GC.GetAllocatedBytesForCurrentThread();
        calculate.Start();
        for (var r = 0; r < repeats; r++)
        {
            Assert.True(NodeBindings.TryResolveForNode(CalculateBindings.NodeType, properties, scope, out _, out _, out var error), error);
        }

        calculate.Stop();
        calculateAllocated = GC.GetAllocatedBytesForCurrentThread() - calculateAllocated;

        var forEach = new Stopwatch();
        var forEachAllocated = GC.GetAllocatedBytesForCurrentThread();
        forEach.Start();
        for (var r = 0; r < repeats; r++)
        {
            for (var i = 0; i < 200; i++)
            {
                var iterationScope = Scope(new[] { ("po", forEachOutput) }, loop: new LoopFrame($"{{\"id\":{i}}}", i, 200));
                Assert.True(NodeBindings.TryResolveForNode("toolkit.http", bodyProperties, iterationScope, out _, out _, out var error), error);
            }
        }

        forEach.Stop();
        forEachAllocated = GC.GetAllocatedBytesForCurrentThread() - forEachAllocated;

        _output.WriteLine($"Calculate, 64 references, ~{Encoding.UTF8.GetByteCount(BigOutput(3500)) / 1024} KB output: {calculate.Elapsed.TotalMilliseconds / repeats:F2} ms per step, {calculateAllocated / repeats / 1024} KB allocated per step");
        _output.WriteLine($"For Each, 200 items x 4 references into a ~{Encoding.UTF8.GetByteCount(forEachOutput) / 1024} KB output: {forEach.Elapsed.TotalMilliseconds / repeats:F1} ms per loop, {forEachAllocated / repeats / 1024} KB allocated per loop");
        Assert.True(calculate.Elapsed > TimeSpan.Zero && forEach.Elapsed > TimeSpan.Zero);
    }
}
