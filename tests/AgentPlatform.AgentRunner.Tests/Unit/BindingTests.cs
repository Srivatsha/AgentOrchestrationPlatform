// File: BindingTests.cs
// Pure unit tests for the binding syntax parser, the resolver and the node-level helpers. They pin
// the contract the Studio's TypeScript parser mirrors, the missing-path behaviour (always an error,
// never a blank), and the security properties: no code execution, no second-order expansion, and
// credential assets that can never be resolved into a value.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Bindings;

using Xunit;

/// <summary>Tests for <see cref="BindingTemplate"/>, <see cref="BindingResolver"/> and <see cref="NodeBindings"/>.</summary>
public sealed class BindingTests
{
    /// <summary>Builds a binding scope with defaults for whatever a test doesn't care about.</summary>
    private static BindingScope Scope(
        string? input = null,
        Dictionary<string, string?>? outputs = null,
        Dictionary<string, AssetBindingValue>? assets = null,
        LoopFrame? loop = null) =>
        new(
            input,
            (outputs ?? new()).ToDictionary(o => o.Key, o => BindingResolver.Retain(o.Value)),
            assets ?? new(),
            loop);

    /// <summary>Parses and resolves a template that must succeed, returning its text.</summary>
    private static string Text(string template, BindingScope scope)
    {
        Assert.True(BindingResolver.TryResolveText(template, scope, out var result, out var error), error);
        return result;
    }

    /// <summary>Parses and resolves a template that must fail, returning the error.</summary>
    private static string Fails(string template, BindingScope scope)
    {
        Assert.False(BindingResolver.TryResolveText(template, scope, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        return error;
    }

    // ------------------------------------------------------------ parser

    /// <summary>Every documented root parses to the right shape.</summary>
    [Theory]
    [InlineData("{{input.amount}}", BindingRoot.Input, null)]
    [InlineData("{{ nodes.fetch_xe.output.body }}", BindingRoot.Node, "fetch_xe")]
    [InlineData("{{nodes.a-b.output}}", BindingRoot.Node, "a-b")]
    [InlineData("{{assets.ApiBaseUrl}}", BindingRoot.Asset, "ApiBaseUrl")]
    [InlineData("{{item.sku}}", BindingRoot.Item, null)]
    [InlineData("{{index}}", BindingRoot.Index, null)]
    [InlineData("{{count}}", BindingRoot.Count, null)]
    public void Parse_AcceptsDocumentedRoots(string text, BindingRoot root, string? id)
    {
        Assert.True(BindingTemplate.TryParse(text, out var template, out var error), error);
        var reference = Assert.Single(template.References);
        Assert.Equal(root, reference.Root);
        Assert.Equal(id, reference.Id);
        Assert.True(template.IsSingleReference);
    }

    /// <summary>Anything that is not a plain reference is rejected - there is nothing to evaluate.</summary>
    [Theory]
    [InlineData("{{input.a + 1}}")]
    [InlineData("{{input.a; DROP TABLE x}}")]
    [InlineData("{{input.a | upper}}")]
    [InlineData("{{eval('1')}}")]
    [InlineData("{{constructor.constructor('x')()}}")]
    [InlineData("{{__proto__.x}}")]
    [InlineData("{{input.'a'}}")]
    [InlineData("{{nodes.x.state}}")]
    [InlineData("{{nodes..output}}")]
    [InlineData("{{assets.}}")]
    [InlineData("{{index.x}}")]
    [InlineData("{{}}")]
    [InlineData("{{input.a")]
    [InlineData("{{input[abc]}}")]
    [InlineData("{{input[-1]}}")]
    public void Parse_RejectsInjectionShapedAndMalformedInput(string text)
    {
        Assert.False(BindingTemplate.TryParse(text, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    /// <summary>The escape produces literal braces and text without braces passes through untouched.</summary>
    [Fact]
    public void Parse_EscapeAndPlainText()
    {
        Assert.Equal("a {{b}} c", Text("a \\{{b}} c", Scope()));
        Assert.Equal("no bindings here", Text("no bindings here", Scope()));
        Assert.Equal("{\"a\":{\"b\":1}}", Text("{\"a\":{\"b\":1}}", Scope()));
    }

    /// <summary>Size limits hold.</summary>
    [Fact]
    public void Parse_EnforcesLimits()
    {
        Assert.False(BindingTemplate.TryParse(new string('x', BindingTemplate.MaxTemplateLength + 1), out _, out _));
        Assert.False(BindingTemplate.TryParse(string.Concat(Enumerable.Repeat("{{index}}", BindingTemplate.MaxReferences + 1)), out _, out _));
    }

    // ------------------------------------------------------------ resolver

    /// <summary>Input, node outputs, indexes and loop values resolve.</summary>
    [Fact]
    public void Resolve_ReadsInputNodesAndLoop()
    {
        var scope = Scope(
            input: "{\"amount\":42,\"who\":{\"name\":\"Ada\"},\"tags\":[\"x\",\"y\"]}",
            outputs: new() { ["fetch"] = "{\"statusCode\":200,\"body\":\"{\\\"rate\\\":1.5}\"}" },
            loop: new LoopFrame("{\"sku\":\"s-1\"}", 2, 5));

        Assert.Equal("42", Text("{{input.amount}}", scope));
        Assert.Equal("Ada!", Text("{{input.who.name}}!", scope));
        Assert.Equal("y", Text("{{input.tags[1]}}", scope));
        Assert.Equal("200", Text("{{nodes.fetch.output.statusCode}}", scope));
        Assert.Equal("s-1 #2 of 5", Text("{{item.sku}} #{{index}} of {{count}}", scope));
    }

    /// <summary>Walking into a JSON string (an HTTP body) parses it, and property names fall back to case-insensitive.</summary>
    [Fact]
    public void Resolve_LooksInsideJsonStrings_AndIsCaseTolerant()
    {
        var scope = Scope(outputs: new() { ["fetch"] = "{\"statusCode\":200,\"body\":\"{\\\"rate\\\":1.5}\"}" });

        Assert.Equal("1.5", Text("{{nodes.fetch.output.Body.rate}}", scope));
        Assert.Equal("200", Text("{{nodes.fetch.output.StatusCode}}", scope));
    }

    /// <summary>An ambiguous case-insensitive match is an error, not a guess.</summary>
    [Fact]
    public void Resolve_AmbiguousCaseInsensitiveMatch_Fails()
    {
        var scope = Scope(input: "{\"a\":1,\"A\":2}");
        Assert.Equal("1", Text("{{input.a}}", scope));
        Fails("{{input.b}}", scope);
        Assert.Contains("no property", Fails("{{input.b}}", scope));
    }

    /// <summary>Every flavour of missing path is an error naming the reference - never an empty string.</summary>
    [Fact]
    public void Resolve_MissingPaths_FailWithClearMessages()
    {
        var scope = Scope(input: "{\"a\":{\"b\":1},\"n\":null,\"list\":[1]}", outputs: new() { ["x"] = "{\"v\":1}", ["empty"] = null });

        Assert.Contains("no property 'zzz'", Fails("{{input.a.zzz}}", scope));
        Assert.Contains("[3]", Fails("{{input.list[3]}}", scope));
        Assert.Contains("is null", Fails("{{input.n}}", scope));
        Assert.Contains("has not run yet", Fails("{{nodes.ghost.output.v}}", scope));
        Assert.Contains("produced no output", Fails("{{nodes.empty.output.v}}", scope));
        Assert.Contains("no input payload", Fails("{{input.a}}", Scope()));
        Assert.Contains("no asset named 'Nope'", Fails("{{assets.Nope}}", scope));
        Assert.Contains("only available inside the body of a for-each", Fails("{{item.sku}}", scope));
        Assert.Contains("only available inside the body of a for-each", Fails("{{index}}", scope));
    }

    /// <summary>Resolved data is inserted verbatim and never re-scanned: data cannot smuggle in new bindings.</summary>
    [Fact]
    public void Resolve_IsSinglePass_NoSecondOrderExpansion()
    {
        var scope = Scope(
            input: "{\"evil\":\"{{assets.Secret}}\"}",
            assets: new() { ["Secret"] = new(AssetBindingKind.Value, "\"s3cr3t\"") });

        Assert.Equal("{{assets.Secret}}", Text("{{input.evil}}", scope));
    }

    /// <summary>A node output too large to retain fails with a size message instead of silently truncating.</summary>
    [Fact]
    public void Resolve_OversizeOutput_FailsClearly()
    {
        var big = "{\"v\":\"" + new string('x', BindingResolver.MaxRetainedOutputBytes) + "\"}";
        var scope = Scope(outputs: new() { ["big"] = big });
        Assert.Contains("above the", Fails("{{nodes.big.output.v}}", scope));
    }

    /// <summary>A single oversize value cannot be inserted.</summary>
    [Fact]
    public void Resolve_OversizeValue_Fails()
    {
        var scope = Scope(input: "{\"v\":\"" + new string('x', BindingResolver.MaxResolvedValueBytes + 10) + "\"}");
        Assert.Contains("larger than", Fails("{{input.v}}", scope));
    }

    // ------------------------------------------------------------ assets / credentials

    /// <summary>Plain asset values resolve (text, number, bool, json path).</summary>
    [Fact]
    public void Resolve_AssetValues()
    {
        var scope = Scope(assets: new()
        {
            ["Base"] = new(AssetBindingKind.Value, "\"https://api.test\""),
            ["Retries"] = new(AssetBindingKind.Value, "3"),
            ["Flag"] = new(AssetBindingKind.Value, "true"),
            ["Cfg"] = new(AssetBindingKind.Value, "{\"region\":\"eu\"}")
        });

        Assert.Equal("https://api.test/v1?r=3&f=true&reg=eu", Text("{{assets.Base}}/v1?r={{assets.Retries}}&f={{assets.Flag}}&reg={{assets.Cfg.region}}", scope));
    }

    /// <summary>
    /// A credential asset can never be resolved - even if a hostile or buggy lookup source attached a
    /// value to the entry, the resolver ignores it, and the error does not echo it.
    /// </summary>
    [Fact]
    public void Resolve_CredentialAsset_IsNeverSubstituted()
    {
        const string secret = "SUPER-SECRET-TOKEN-123";
        var scope = Scope(assets: new() { ["ProdKey"] = new(AssetBindingKind.Credential, "\"" + secret + "\"") });

        var error = Fails("Bearer {{assets.ProdKey}}", scope);
        Assert.DoesNotContain(secret, error);
        Assert.Contains("credential asset", error);

        Assert.False(BindingResolver.TryResolveJson("{{assets.ProdKey}}", scope, out var json, out var jsonError));
        Assert.DoesNotContain(secret, json + jsonError);
    }

    /// <summary>A missing-kind asset reads as not found.</summary>
    [Fact]
    public void Resolve_MissingAssetKind_Fails()
    {
        var scope = Scope(assets: new() { ["Gone"] = new(AssetBindingKind.Missing, null) });
        Assert.Contains("no asset named 'Gone'", Fails("{{assets.Gone}}", scope));
    }

    // ------------------------------------------------------------ typed JSON

    /// <summary>A single reference keeps its JSON type; mixed text becomes a string.</summary>
    [Fact]
    public void ResolveJson_KeepsTypeForSingleReference()
    {
        var scope = Scope(input: "{\"n\":7,\"o\":{\"k\":[1,2]},\"s\":\"hi\"}");

        Assert.True(BindingResolver.TryResolveJson("{{input.n}}", scope, out var number, out _));
        Assert.Equal("7", number);
        Assert.True(BindingResolver.TryResolveJson("{{input.o}}", scope, out var obj, out _));
        Assert.Equal("{\"k\":[1,2]}", obj);
        Assert.True(BindingResolver.TryResolveJson("n={{input.n}}", scope, out var text, out _));
        Assert.Equal("\"n=7\"", text);
        Assert.True(BindingResolver.TryResolveJson("literal", scope, out var literal, out _));
        Assert.Equal("\"literal\"", literal);
    }

    // ------------------------------------------------------------ NodeBindings

    /// <summary>The runner and the Studio agree on which properties are bindable.</summary>
    [Fact]
    public void BindableKeys_AreTheInputRoleProperties()
    {
        Assert.Equal(new[] { "Url", "Body" }, NodeBindings.BindableKeys("toolkit.http"));
        Assert.Equal(new[] { "Message", "Title" }, NodeBindings.BindableKeys("notify.webhook"));
        Assert.Equal(new[] { "TaskInput" }, NodeBindings.BindableKeys("harness.turn"));
        Assert.Empty(NodeBindings.BindableKeys("wait.timer"));
        Assert.Empty(NodeBindings.BindableKeys("approval.human"));
    }

    /// <summary>Config-role properties (a prompt, a credential scope) are never touched, even if they contain braces.</summary>
    [Fact]
    public void ResolveForNode_LeavesConfigPropertiesAlone_AndReusesDictionaryWhenNothingBound()
    {
        IReadOnlyDictionary<string, string> props = new Dictionary<string, string>
        {
            ["SystemInstructions"] = "Reply with {{json}}",
            ["ScopeName"] = "{{assets.ProdKey}}",
            ["TaskInput"] = "plain"
        };

        Assert.True(NodeBindings.TryResolveForNode("harness.turn", props, Scope(), out var resolved, out var prev, out _));
        Assert.Same(props, resolved);
        Assert.Null(prev);

        Assert.True(NodeBindings.TryResolveForNode("toolkit.http", props, Scope(), out var tk, out _, out _));
        Assert.Equal("{{assets.ProdKey}}", tk["ScopeName"]);
    }

    /// <summary>A failing property names itself in the error.</summary>
    [Fact]
    public void ResolveForNode_NamesTheFailingProperty()
    {
        IReadOnlyDictionary<string, string> props = new Dictionary<string, string> { ["Url"] = "https://x/{{input.id}}" };
        Assert.False(NodeBindings.TryResolveForNode("toolkit.http", props, Scope(input: "{}"), out _, out _, out var error));
        Assert.Contains("Property 'Url'", error);
        Assert.Contains("input.id", error);
    }

    /// <summary>A bound decision Field becomes a synthetic previous output, keeping the JSON type.</summary>
    [Fact]
    public void ResolveForNode_DecisionField_BecomesSyntheticValue()
    {
        IReadOnlyDictionary<string, string> props = new Dictionary<string, string> { ["Field"] = "{{nodes.score.output.n}}", ["Operator"] = "GreaterThanOrEqual", ["ExpectedValue"] = "5" };
        var scope = Scope(outputs: new() { ["score"] = "{\"n\":7}" });

        Assert.True(NodeBindings.TryResolveForNode("decision", props, scope, out var resolved, out var prev, out _));
        Assert.Equal(NodeBindings.BoundDecisionField, resolved["Field"]);
        Assert.Equal("{\"boundValue\":7}", prev);

        IReadOnlyDictionary<string, string> mixed = new Dictionary<string, string> { ["Field"] = "x{{nodes.score.output.n}}" };
        Assert.False(NodeBindings.TryResolveForNode("decision", mixed, scope, out _, out _, out var error));
        Assert.Contains("exactly one binding", error);
    }

    /// <summary>References are collected only from bindable properties.</summary>
    [Fact]
    public void CollectReferences_OnlyFromBindableProperties()
    {
        var nodes = new (string, IReadOnlyDictionary<string, string>)[]
        {
            ("toolkit.http", new Dictionary<string, string> { ["Url"] = "{{assets.Base}}/{{nodes.a.output.id}}", ["ScopeName"] = "{{nodes.zzz.output.q}}" }),
            ("transform.set", new Dictionary<string, string> { ["Fields"] = "x = {{nodes.b.output.v}}" }),
            ("harness.turn", new Dictionary<string, string> { ["SystemInstructions"] = "{{nodes.ignored.output.q}}" })
        };

        NodeBindings.CollectReferences(nodes, out var nodeIds, out var assetNames);
        Assert.Equal(new[] { "a", "b" }, nodeIds.OrderBy(x => x));
        Assert.Equal(new[] { "Base" }, assetNames);
    }

    // ------------------------------------------------------------ transform

    /// <summary>A transform builds a typed object from expressions.</summary>
    [Fact]
    public void Transform_BuildsTypedObject()
    {
        var scope = Scope(input: "{\"amount\":10,\"ccy\":\"EUR\"}", outputs: new() { ["f"] = "{\"body\":\"{\\\"rate\\\":1.5}\"}" });
        var props = new Dictionary<string, string>
        {
            ["Fields"] = "# comment\namount = {{input.amount}}\nrate = {{nodes.f.output.body.rate}}\nlabel = {{input.amount}} {{input.ccy}}\nfixed = hello"
        };

        Assert.True(NodeBindings.TryExecuteTransform(props, null, scope, out var json, out var count, out var error), error);
        Assert.Equal(4, count);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Number, doc.RootElement.GetProperty("amount").ValueKind);
        Assert.Equal(1.5, doc.RootElement.GetProperty("rate").GetDouble());
        Assert.Equal("10 EUR", doc.RootElement.GetProperty("label").GetString());
        Assert.Equal("hello", doc.RootElement.GetProperty("fixed").GetString());
    }

    /// <summary>Merge keeps the previous object's other fields; invalid configs and missing paths fail.</summary>
    [Fact]
    public void Transform_MergeAndFailures()
    {
        var scope = Scope(input: "{\"a\":1}");

        Assert.True(NodeBindings.TryExecuteTransform(
            new Dictionary<string, string> { ["Fields"] = "b = {{input.a}}", ["Mode"] = "merge" }, "{\"keep\":true,\"b\":0}", scope, out var merged, out _, out _));
        using (var doc = JsonDocument.Parse(merged))
        {
            Assert.True(doc.RootElement.GetProperty("keep").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("b").GetInt32());
        }

        Assert.False(NodeBindings.TryExecuteTransform(new Dictionary<string, string> { ["Fields"] = "b = {{input.missing}}" }, null, scope, out _, out _, out var missing));
        Assert.Contains("Field 'b'", missing);
        Assert.False(NodeBindings.TryExecuteTransform(new Dictionary<string, string> { ["Fields"] = "" }, null, scope, out _, out _, out _));
        Assert.False(NodeBindings.TryExecuteTransform(new Dictionary<string, string> { ["Fields"] = "no equals sign" }, null, scope, out _, out _, out _));
        Assert.False(NodeBindings.TryExecuteTransform(new Dictionary<string, string> { ["Fields"] = "a = 1\na = 2" }, null, scope, out _, out _, out var dup));
        Assert.Contains("more than once", dup);
        Assert.False(NodeBindings.TryExecuteTransform(new Dictionary<string, string> { ["Fields"] = "a = 1", ["Mode"] = "bogus" }, null, scope, out _, out _, out _));
        Assert.False(NodeBindings.TryExecuteTransform(new Dictionary<string, string> { ["Fields"] = "a = 1", ["Mode"] = "merge" }, "[1]", scope, out _, out _, out _));
    }
}
