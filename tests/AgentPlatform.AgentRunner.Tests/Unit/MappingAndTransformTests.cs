// File: MappingAndTransformTests.cs
// Unit tests of the JSON mapping (agent contracts, ADR 0002) and the data.transform node built on it: the MappingEvaluator's semantics (typed single bindings,
// interpolation, nesting, arrays, literals, $optional, missing path = error, caps, no second-pass resolution, credential assets refused), how NodeBindings
// resolves a node's mapping (the "...Resolved" copy, retained-output collection), and the DataTransformNodeExecutor (pure, declared output schema, unresolved refused).
// The AP fixture mapping is used: the Document Extractor's result mapped into the Validator's input.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using Xunit;

/// <summary>Mapping evaluation and the data.transform node.</summary>
public sealed class MappingAndTransformTests
{
    private const string ExtractOutput = "{\"status\":\"succeeded\",\"summary\":\"ok\",\"result\":{\"vendorName\":\"Acme\",\"invoiceNumber\":\"INV-1\",\"currency\":\"USD\",\"total\":594,"
        + "\"lines\":[{\"description\":\"Hose\",\"quantity\":4,\"unitPrice\":125.5,\"amount\":502}]},\"artifacts\":[{\"name\":\"scan.pdf\",\"ref\":\"00000000-0000-0000-0000-000000000001\"}]}";

    private static BindingScope Scope(string? input = null, params (string Id, string Json)[] outputs) => new(
        input,
        outputs.ToDictionary(o => o.Id, o => BindingResolver.Retain(o.Json), StringComparer.Ordinal),
        new Dictionary<string, AssetBindingValue>
        {
            ["Rate"] = new(AssetBindingKind.Value, "1.5"),
            ["Key"] = new(AssetBindingKind.Credential, null),
        },
        null);

    private static string Evaluate(string mapping, BindingScope? scope = null)
    {
        Assert.True(MappingEvaluator.TryEvaluate(mapping, scope ?? Scope(null, ("extract", ExtractOutput)), out var json, out var error), error);
        return json;
    }

    private static string Fails(string mapping, BindingScope? scope = null)
    {
        Assert.False(MappingEvaluator.TryEvaluate(mapping, scope ?? Scope(null, ("extract", ExtractOutput)), out _, out var error));
        return error;
    }

    /// <summary>A single binding keeps its JSON type; text with bindings in it is interpolated text; literals are kept; objects and lists nest.</summary>
    [Fact]
    public void Mapping_TypesNestingAndLiterals()
    {
        var json = Evaluate("{\"total\":\"{{nodes.extract.output.result.total}}\",\"label\":\"Invoice {{nodes.extract.output.result.invoiceNumber}} ({{nodes.extract.output.result.currency}})\","
            + "\"first\":\"{{nodes.extract.output.result.lines[0]}}\",\"nested\":{\"v\":\"{{nodes.extract.output.result.vendorName}}\",\"list\":[\"{{nodes.extract.output.result.total}}\",\"x\",7,true,null]},"
            + "\"rate\":\"{{assets.Rate}}\",\"fixed\":\"USD\",\"n\":5,\"flag\":false,\"nothing\":null,\"ref\":\"{{nodes.extract.output.artifacts[0].ref}}\"}");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Number, root.GetProperty("total").ValueKind);
        Assert.Equal(594, root.GetProperty("total").GetInt32());
        Assert.Equal("Invoice INV-1 (USD)", root.GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Object, root.GetProperty("first").ValueKind);
        Assert.Equal(502, root.GetProperty("first").GetProperty("amount").GetInt32());
        Assert.Equal("Acme", root.GetProperty("nested").GetProperty("v").GetString());
        var list = root.GetProperty("nested").GetProperty("list");
        Assert.Equal(5, list.GetArrayLength());
        Assert.Equal(594, list[0].GetInt32());
        Assert.Equal(JsonValueKind.Null, list[4].ValueKind);
        Assert.Equal(1.5, root.GetProperty("rate").GetDouble());
        Assert.Equal("USD", root.GetProperty("fixed").GetString());
        Assert.False(root.GetProperty("flag").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("nothing").ValueKind);
        Assert.Equal("00000000-0000-0000-0000-000000000001", root.GetProperty("ref").GetString());
    }

    /// <summary>A missing path is an error naming the mapping path and the reference (never a blank), the same rule as every binding.</summary>
    [Fact]
    public void MissingPath_IsAnError_NamingThePath()
    {
        var error = Fails("{\"a\":{\"b\":\"{{nodes.extract.output.result.nope}}\"}}");
        Assert.Contains("a.b", error, StringComparison.Ordinal);
        Assert.Contains("nodes.extract.output.result.nope", error, StringComparison.Ordinal);
        Assert.Contains("no property 'nope'", error, StringComparison.Ordinal);

        Assert.Contains("has not run yet", Fails("{\"a\":\"{{nodes.other.output.x}}\"}"), StringComparison.Ordinal);
        Assert.Contains("no element [3]", Fails("{\"a\":\"{{nodes.extract.output.result.lines[3]}}\"}"), StringComparison.Ordinal);
    }

    /// <summary>$optional omits a member or list element when the path is missing or null, and keeps the value when it resolves.</summary>
    [Fact]
    public void Optional_OmitsWhenMissing_KeepsWhenPresent()
    {
        var json = Evaluate("{\"present\":{\"$optional\":\"{{nodes.extract.output.result.total}}\"},\"absent\":{\"$optional\":\"{{nodes.extract.output.result.nope}}\"},"
            + "\"list\":[{\"$optional\":\"{{nodes.other.output.x}}\"},\"keep\"],\"fromInput\":{\"$optional\":\"{{input.missing}}\"}}");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(594, root.GetProperty("present").GetInt32());
        Assert.False(root.TryGetProperty("absent", out _));
        Assert.False(root.TryGetProperty("fromInput", out _));
        Assert.Equal(1, root.GetProperty("list").GetArrayLength());
        Assert.Equal("keep", root.GetProperty("list")[0].GetString());
    }

    /// <summary>A resolved value is never scanned again, and a credential asset can never be mapped.</summary>
    [Fact]
    public void ResolvedValues_AreNotRescanned_AndCredentialsAreRefused()
    {
        var scope = Scope(null, ("extract", "{\"result\":{\"note\":\"{{assets.Key}} and {{nodes.extract.output.result}}\"}}"));
        var json = Evaluate("{\"copy\":\"{{nodes.extract.output.result.note}}\"}", scope);
        Assert.Contains("{{assets.Key}}", json, StringComparison.Ordinal);

        Assert.Contains("credential asset", Fails("{\"k\":\"{{assets.Key}}\"}"), StringComparison.Ordinal);
    }

    /// <summary>The mapping's shape is validated: not an object, bad JSON, bad binding, bad $optional, depth, value count and size caps.</summary>
    [Fact]
    public void ShapeAndCaps_AreEnforced()
    {
        Assert.False(MappingEvaluator.TryValidate("[1]", out _));
        Assert.False(MappingEvaluator.TryValidate("{bad", out _));
        Assert.False(MappingEvaluator.TryValidate("", out _));
        Assert.False(MappingEvaluator.TryValidate("{\"a\":\"{{nodes.x.output.}}\"}", out var bindingError));
        Assert.Contains("a", bindingError, StringComparison.Ordinal);
        Assert.False(MappingEvaluator.TryValidate("{\"a\":{\"$optional\":7}}", out _));
        Assert.False(MappingEvaluator.TryValidate("{\"a\":{\"$optional\":\"{{input.x}}\",\"b\":1}}", out _));
        Assert.True(MappingEvaluator.TryValidate("{\"a\":{\"b\":{\"c\":1}}}", out _));

        var deep = string.Concat(Enumerable.Repeat("{\"a\":", MappingEvaluator.MaxDepth + 1)) + "1" + new string('}', MappingEvaluator.MaxDepth + 1);
        Assert.False(MappingEvaluator.TryValidate(deep, out var depthError));
        Assert.Contains("levels deep", depthError, StringComparison.Ordinal);

        var many = "{" + string.Join(",", Enumerable.Range(0, MappingEvaluator.MaxValues + 5).Select(i => $"\"k{i}\":{i}")) + "}";
        Assert.False(MappingEvaluator.TryValidate(many, out var countError));
        Assert.Contains("values", countError, StringComparison.Ordinal);

        var big = "{\"a\":\"" + new string('x', MappingEvaluator.MaxMappingBytes) + "\"}";
        Assert.False(MappingEvaluator.TryValidate(big, out var sizeError));
        Assert.Contains("larger than", sizeError, StringComparison.Ordinal);
    }

    /// <summary>A resolved object over the output cap is refused (a reference to a large value cannot grow the state without bound).</summary>
    [Fact]
    public void ResolvedOutputOverTheCap_IsRefused()
    {
        var chunk = new string('y', 60_000);
        var scope = Scope(null, ("big", "{\"v\":\"" + chunk + "\"}"));
        var mapping = "{\"a\":\"{{nodes.big.output.v}}\",\"b\":\"{{nodes.big.output.v}}\",\"c\":\"{{nodes.big.output.v}}\"}";
        Assert.Contains("larger than", Fails(mapping, scope), StringComparison.Ordinal);
    }

    /// <summary>References are found by walking the JSON (including inside $optional and arrays), so the orchestrator retains the outputs the mapping reads.</summary>
    [Fact]
    public void FindReferences_WalksTheJson()
    {
        var refs = MappingEvaluator.FindReferences("{\"a\":\"{{nodes.x.output.a}}\",\"b\":[\"{{nodes.y.output.b}}\",{\"$optional\":\"{{nodes.z.output.c}}\"}],\"c\":\"{{input.q}}\",\"d\":\"plain\"}");
        Assert.Equal(new[] { "x", "y", "z" }, refs.Where(r => r.Root == BindingRoot.Node).Select(r => r.Id!).OrderBy(i => i, StringComparer.Ordinal));
        Assert.Empty(MappingEvaluator.FindReferences("not json"));

        NodeBindings.CollectReferences(
            new (string, IReadOnlyDictionary<string, string>)[]
            {
                ("data.transform", new Dictionary<string, string> { ["Mapping"] = "{\"a\":\"{{nodes.x.output.a}}\"}" }),
                ("agent.invoke", new Dictionary<string, string> { ["InputBindings"] = "{\"q\":\"{{nodes.y.output.q}}\",\"r\":\"{{assets.Rate}}\"}", ["TaskInput"] = "{{nodes.w.output.t}}" }),
            },
            out var nodeIds, out var assets);
        Assert.Equal(new[] { "w", "x", "y" }, nodeIds.OrderBy(i => i, StringComparer.Ordinal));
        Assert.Equal(new[] { "Rate" }, assets);
    }

    /// <summary>NodeBindings resolves a mapping property into a typed "...Resolved" copy beside the authored text, leaves a binding-free node untouched, and fails a missing path.</summary>
    [Fact]
    public void NodeBindings_ResolvesMappingsIntoResolvedCopy()
    {
        var scope = Scope(null, ("extract", ExtractOutput));
        var transform = new Dictionary<string, string> { ["Mapping"] = "{\"total\":\"{{nodes.extract.output.result.total}}\"}" };
        Assert.True(NodeBindings.TryResolveForNode("data.transform", transform, scope, out var resolved, out _, out var error), error);
        Assert.Equal("{\"total\":594}", resolved["MappingResolved"]);
        Assert.Equal(transform["Mapping"], resolved["Mapping"]);

        var agent = new Dictionary<string, string> { ["AgentId"] = "a", ["InputBindings"] = "{\"v\":\"{{nodes.extract.output.result.vendorName}}\"}" };
        Assert.True(NodeBindings.TryResolveForNode("agent.invoke", agent, scope, out var agentResolved, out _, out error), error);
        Assert.Equal("{\"v\":\"Acme\"}", agentResolved["InputBindingsResolved"]);

        var literal = new Dictionary<string, string> { ["Mapping"] = "{\"a\":1}" };
        Assert.True(NodeBindings.TryResolveForNode("data.transform", literal, scope, out var untouched, out _, out _));
        Assert.Same(literal, untouched);

        var missing = new Dictionary<string, string> { ["Mapping"] = "{\"a\":\"{{nodes.extract.output.result.zzz}}\"}" };
        Assert.False(NodeBindings.TryResolveForNode("data.transform", missing, scope, out _, out _, out error));
        Assert.Contains("Property 'Mapping'", error, StringComparison.Ordinal);
    }

    /// <summary>The AP fixture mapping turns the extractor's result into the validator's input, and the result satisfies the declared output schema.</summary>
    [Fact]
    public void ApMapping_ProducesTheValidatorInput()
    {
        var json = Evaluate(ApContractFixtures.TransformMapping);
        Assert.Empty(JsonSchemaValidator.Default.Validate(ApContractFixtures.TransformOutputSchema, json));
        using var document = JsonDocument.Parse(json);
        Assert.Equal("Acme", document.RootElement.GetProperty("subject").GetProperty("vendorName").GetString());
        Assert.Equal(502, document.RootElement.GetProperty("subject").GetProperty("firstLineAmount").GetInt32());
        Assert.Equal(2, document.RootElement.GetProperty("rules").GetArrayLength());
    }

    // ------------------------------------------------------------------ the node executor

    private static NodeContext Node(params (string Key, string Value)[] properties) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "map", "data.transform", properties.ToDictionary(p => p.Key, p => p.Value), 1, null, null);

    /// <summary>The executor emits the resolved mapping as the output, with a count-only summary; the same input always gives the same output (pure).</summary>
    [Fact]
    public async Task Executor_EmitsTheResolvedMapping_Deterministically()
    {
        var executor = new DataTransformNodeExecutor();
        var context = Node(("Mapping", "{\"total\":\"{{nodes.extract.output.result.total}}\"}"), ("MappingResolved", "{\"total\":594}"));

        var first = await executor.ExecuteAsync(context, default);
        var second = await executor.ExecuteAsync(context, default);

        Assert.Equal(NodeExecutionStatus.Succeeded, first.Status);
        Assert.Equal("{\"total\":594}", first.OutputPayloadJson);
        Assert.Equal("Mapped 1 field(s).", first.OutputSummary);
        Assert.Equal(first, second);
    }

    /// <summary>A mapping without bindings is evaluated as a literal; one with bindings that arrives unresolved is refused (resolved data is never scanned again).</summary>
    [Fact]
    public async Task Executor_LiteralMappingRuns_UnresolvedBindingsAreRefused()
    {
        var executor = new DataTransformNodeExecutor();

        var literal = await executor.ExecuteAsync(Node(("Mapping", "{\"a\":{\"b\":[1,2]},\"c\":\"x\",\"o\":{\"$optional\":\"plain\"}}")), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, literal.Status);
        Assert.Equal("{\"a\":{\"b\":[1,2]},\"c\":\"x\",\"o\":\"plain\"}", literal.OutputPayloadJson);

        var unresolved = await executor.ExecuteAsync(Node(("Mapping", "{\"a\":\"{{input.x}}\"}")), default);
        Assert.Equal(NodeExecutionStatus.Failed, unresolved.Status);
        Assert.Equal(NodeErrorCategory.Validation, unresolved.ErrorCategory);

        var none = await executor.ExecuteAsync(Node(), default);
        Assert.Equal(NodeErrorCategory.Validation, none.ErrorCategory);

        var bad = await executor.ExecuteAsync(Node(("Mapping", "[1]")), default);
        Assert.Equal(NodeErrorCategory.Validation, bad.ErrorCategory);
    }

    /// <summary>A declared OutputSchemaJson is enforced: a conforming object passes, a non-conforming one is a Validation failure that says where (not the values), and an unusable schema is refused.</summary>
    [Fact]
    public async Task Executor_EnforcesTheDeclaredOutputSchema()
    {
        var executor = new DataTransformNodeExecutor();
        var good = await executor.ExecuteAsync(Node(("Mapping", ApContractFixtures.TransformMapping), ("MappingResolved", Evaluate(ApContractFixtures.TransformMapping)), ("OutputSchemaJson", ApContractFixtures.TransformOutputSchema)), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, good.Status);

        var wrong = "{\"subject\":{\"vendorName\":\"Acme\",\"total\":\"SECRET-VALUE-594\"},\"rules\":[]}";
        var bad = await executor.ExecuteAsync(Node(("Mapping", ApContractFixtures.TransformMapping), ("MappingResolved", wrong), ("OutputSchemaJson", ApContractFixtures.TransformOutputSchema)), default);
        Assert.Equal(NodeExecutionStatus.Failed, bad.Status);
        Assert.Equal(NodeErrorCategory.Validation, bad.ErrorCategory);
        Assert.Contains("$.subject.total", bad.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-VALUE-594", bad.ErrorMessage, StringComparison.Ordinal);

        var unusable = await executor.ExecuteAsync(Node(("Mapping", "{\"a\":1}"), ("OutputSchemaJson", "{\"$ref\":\"https://evil.example/x\"}")), default);
        Assert.Equal(NodeErrorCategory.Validation, unusable.ErrorCategory);
    }
}
