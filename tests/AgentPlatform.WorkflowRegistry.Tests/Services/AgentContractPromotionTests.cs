// File: AgentContractPromotionTests.cs
// Pure-logic tests of the agent contract rules in the promotion gate (ADR 0002): AGENT_INPUT_MISMATCH for an agent.invoke node whose InputBindings do not fit the
// pinned version's input schema (missing required field, a field a closed schema forbids, an incompatible type, a typo in a path to an upstream result), the
// guarantee that unknown sources are accepted, the data.transform mapping rules, and the save-time bounds. They use the AP fixture schemas (Document Extractor to
// transform to Validator). The same rules against real catalog rows are proved in the Agent Runner suite (AgentContractsEndToEndTests).

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>The agent contract promotion rules.</summary>
public class AgentContractPromotionTests
{
    private static readonly (string, string)[] NoScopes = Array.Empty<(string, string)>();
    private static readonly Guid ExtractorAgent = Guid.NewGuid();
    private static readonly Guid ExtractorVersion = Guid.NewGuid();
    private static readonly Guid ValidatorAgent = Guid.NewGuid();
    private static readonly Guid ValidatorVersion = Guid.NewGuid();

    /// <summary>The pins for the extractor and the validator (or, when given, a validator whose input schema is different).</summary>
    private static IReadOnlyDictionary<Guid, ResolvedAgentPin> Pins(string? validatorInput = null, string? extractorOutput = null, bool extractorSchemaLess = false) =>
        new Dictionary<Guid, ResolvedAgentPin>
        {
            [ExtractorVersion] = new(ExtractorVersion, ExtractorAgent, true, false, Array.Empty<ResolvedToolPin>(), 0,
                extractorSchemaLess ? null : ApContractFixtures.ExtractorInput, extractorSchemaLess ? null : extractorOutput ?? ApContractFixtures.ExtractorOutput),
            [ValidatorVersion] = new(ValidatorVersion, ValidatorAgent, true, false, Array.Empty<ResolvedToolPin>(), 0,
                validatorInput ?? ApContractFixtures.ValidatorInput, ApContractFixtures.ValidatorOutput),
        };

    /// <summary>An agent.invoke node.</summary>
    private static GraphNode Agent(string id, Guid agent, Guid version, params (string Key, string Value)[] more) =>
        new(id, "agent.invoke", id, new Dictionary<string, string>(more.ToDictionary(p => p.Key, p => p.Value))
        {
            ["AgentId"] = agent.ToString(),
            ["AgentVersionId"] = version.ToString(),
        });

    /// <summary>A data.transform node.</summary>
    private static GraphNode Transform(string id, string mapping, string? outputSchema = null)
    {
        var properties = new Dictionary<string, string> { ["Mapping"] = mapping };
        if (outputSchema is not null)
        {
            properties["OutputSchemaJson"] = outputSchema;
        }

        return new GraphNode(id, "data.transform", id, properties);
    }

    /// <summary>Builds the AP chain extract, map, validate, end.</summary>
    private static WorkflowGraphDocument Chain(string validatorBindings, string? mapping = null, string? mapOutputSchema = null, bool withMap = true) =>
        withMap
            ? new WorkflowGraphDocument(
                "extract",
                new[]
                {
                    Agent("extract", ExtractorAgent, ExtractorVersion, ("InputBindings", "{\"text\":\"{{input.invoiceText}}\"}")),
                    Transform("map", mapping ?? ApContractFixtures.TransformMapping, mapOutputSchema ?? ApContractFixtures.TransformOutputSchema),
                    Agent("validate", ValidatorAgent, ValidatorVersion, ("InputBindings", validatorBindings)),
                    new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
                },
                new[] { Edge("extract", "map"), Edge("map", "validate"), Edge("validate", "end") })
            : new WorkflowGraphDocument(
                "extract",
                new[]
                {
                    Agent("extract", ExtractorAgent, ExtractorVersion, ("InputBindings", "{\"text\":\"{{input.invoiceText}}\"}")),
                    Agent("validate", ValidatorAgent, ValidatorVersion, ("InputBindings", validatorBindings)),
                    new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
                },
                new[] { Edge("extract", "validate"), Edge("validate", "end") });

    private static GraphEdge Edge(string from, string to) => new($"{from}-{to}", from, to, EdgeConditionType.Always);

    /// <summary>Validates and returns only the agent contract issues.</summary>
    private static IReadOnlyList<PromotionIssue> Check(WorkflowGraphDocument graph, IReadOnlyDictionary<Guid, ResolvedAgentPin>? pins = null) =>
        PromotionGraphValidator.Validate(graph, NoScopes, pins ?? Pins())
            .Where(i => i.Code is "AGENT_INPUT_MISMATCH" or "TRANSFORM_MAPPING_INVALID" or "BINDING_NODE_NOT_UPSTREAM" or "TRANSFORM_OUTPUT_SCHEMA_INVALID")
            .ToList();

    private const string GoodValidatorBindings = "{\"subject\":\"{{nodes.map.output.subject}}\",\"rules\":\"{{nodes.map.output.rules}}\"}";

    /// <summary>Extractor to transform to validator, wired correctly, has no promotion problem and no other issue at all.</summary>
    [Fact]
    public void ExtractorToTransformToValidator_Passes()
    {
        var all = PromotionGraphValidator.Validate(Chain(GoodValidatorBindings), NoScopes, Pins());
        Assert.Empty(all);
    }

    /// <summary>A wrong field type is AGENT_INPUT_MISMATCH with the node id and the field, in the standard issue shape.</summary>
    [Fact]
    public void WrongFieldType_IsInputMismatch_WithNodeAndField()
    {
        // The transform now declares 'subject' as text, but the validator needs an object.
        var wrongSchema = "{\"type\":\"object\",\"properties\":{\"subject\":{\"type\":\"string\"},\"rules\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}}}";

        var issue = Assert.Single(Check(Chain(GoodValidatorBindings, mapOutputSchema: wrongSchema)));

        Assert.Equal("AGENT_INPUT_MISMATCH", issue.Code);
        Assert.Equal("validate", issue.NodeId);
        Assert.Equal("subject", issue.Field);
        Assert.Contains("object", issue.Message, StringComparison.Ordinal);
        Assert.Contains("string", issue.Message, StringComparison.Ordinal);
    }

    /// <summary>Direct bindings from the extractor's envelope: the result object fits, the summary and a number do not, and a list fits a list.</summary>
    [Theory]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result}}\",\"rules\":[\"a\"]}", 0)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.summary}}\",\"rules\":[\"a\"]}", 1)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result.total}}\",\"rules\":[\"a\"]}", 1)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result}}\",\"rules\":\"{{nodes.extract.output.status}}\"}", 1)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result}}\",\"rules\":\"{{nodes.extract.output.result.lines}}\"}", 0)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result}}\",\"rules\":\"{{nodes.extract.output.artifacts}}\"}", 0)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result}}\",\"reference\":\"{{nodes.extract.output.artifacts[0].ref}}\"}", 1)]
    [InlineData("{\"subject\":\"{{nodes.extract.output.result}}\",\"reference\":\"{{nodes.extract.output.result.fieldConfidence}}\"}", 0)]
    public void DirectBindings_AreTypeChecked(string bindings, int expectedIssues) =>
        Assert.Equal(expectedIssues, Check(Chain(bindings, withMap: false)).Count);

    /// <summary>A typo in a path into a closed upstream result schema is caught, naming the field.</summary>
    [Fact]
    public void TypoInPathToClosedResult_IsMismatch()
    {
        var issues = Check(Chain("{\"subject\":{\"x\":\"{{nodes.extract.output.result.totl}}\"},\"rules\":[\"a\"]}", withMap: false));
        var issue = Assert.Single(issues);
        Assert.Equal("subject.x", issue.Field);
        Assert.Contains("does not have", issue.Message, StringComparison.Ordinal);
    }

    /// <summary>A required input field the bindings leave out, and a field a closed schema forbids, are both reported.</summary>
    [Fact]
    public void MissingRequiredField_AndForbiddenField_AreReported()
    {
        var issues = Check(Chain("{\"rules\":[\"a\"],\"bogus\":1}", withMap: false));
        Assert.Contains(issues, i => i.Field == "subject" && i.Message.Contains("required", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Field == "bogus");
    }

    /// <summary>No InputBindings and no TaskInput: every required field is missing. A TaskInput-only node is not judged.</summary>
    [Fact]
    public void NoBindings_ReportsRequiredFields_ButTaskInputIsNotJudged()
    {
        var none = new WorkflowGraphDocument("validate", new[] { Agent("validate", ValidatorAgent, ValidatorVersion), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
            new[] { Edge("validate", "end") });
        Assert.Contains(Check(none), i => i.Field == "subject");

        var withTask = new WorkflowGraphDocument("validate", new[] { Agent("validate", ValidatorAgent, ValidatorVersion, ("TaskInput", "{{input.json}}")), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
            new[] { Edge("validate", "end") });
        Assert.Empty(Check(withTask));
    }

    /// <summary>InputBindings that are not JSON, or not an object, are one mismatch on the whole mapping.</summary>
    [Theory]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    public void MalformedInputBindings_IsMismatch(string bindings)
    {
        var issue = Assert.Single(Check(Chain(bindings, withMap: false)));
        Assert.Equal("$", issue.Field);
    }

    /// <summary>Unknown sources are accepted: the trigger payload, assets, an item, a node type with no declared schema, a field the schema does not say, a schema-less agent's other members.</summary>
    [Fact]
    public void UnknownSources_AreAccepted()
    {
        var bindings = "{\"subject\":\"{{input.invoice}}\",\"rules\":\"{{assets.Rules}}\",\"reference\":\"{{nodes.plain.output.whatever}}\"}";
        var graph = new WorkflowGraphDocument(
            "plain",
            new[]
            {
                new GraphNode("plain", "transform.set", "plain", new Dictionary<string, string> { ["Fields"] = "a = 1" }),
                Agent("validate", ValidatorAgent, ValidatorVersion, ("InputBindings", bindings)),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[] { Edge("plain", "validate"), Edge("validate", "end") });
        Assert.Empty(Check(graph));

        // An upstream agent with no output schema: result is { text }, so result.text is text (a mismatch for an object field) and agentId is not typed here (accepted).
        var schemaLess = Chain("{\"subject\":\"{{nodes.extract.output.result.text}}\",\"rules\":[\"a\"]}", withMap: false);
        var textIssue = Assert.Single(Check(schemaLess, Pins(extractorSchemaLess: true)));
        Assert.Equal("subject", textIssue.Field);
        Assert.Empty(Check(Chain("{\"subject\":\"{{nodes.extract.output.agentId}}\",\"rules\":[\"a\"]}", withMap: false), Pins(extractorSchemaLess: true)));
    }

    /// <summary>The check runs against the pinned version's CURRENT schema, so a schema change on the pinned version (a new required field) is caught.</summary>
    [Fact]
    public void PinnedVersionSchemaChange_IsCaught()
    {
        var graph = Chain(GoodValidatorBindings);
        Assert.Empty(Check(graph));

        var changed = "{\"type\":\"object\",\"properties\":{\"subject\":{\"type\":\"object\"},\"rules\":{\"type\":\"array\"},\"ticketId\":{\"type\":\"string\"}},\"required\":[\"subject\",\"ticketId\"]}";
        Assert.Contains(Check(graph, Pins(validatorInput: changed)), i => i.Code == "AGENT_INPUT_MISMATCH" && i.Field == "ticketId");

        var nowNumber = "{\"type\":\"object\",\"properties\":{\"subject\":{\"type\":\"number\"},\"rules\":{\"type\":\"array\"}},\"required\":[\"subject\"]}";
        Assert.Contains(Check(graph, Pins(validatorInput: nowNumber)), i => i.Field == "subject");
    }

    /// <summary>An optional wrapper is judged by the type of what it wraps; integers and numbers are compatible.</summary>
    [Fact]
    public void OptionalWrapper_AndIntegerNumber_AreHandled()
    {
        Assert.Empty(Check(Chain("{\"subject\":{\"$optional\":\"{{nodes.extract.output.result}}\"},\"rules\":[\"a\"]}", withMap: false)));
        Assert.Single(Check(Chain("{\"subject\":{\"$optional\":\"{{nodes.extract.output.summary}}\"},\"rules\":[\"a\"]}", withMap: false)));

        var numeric = "{\"type\":\"object\",\"properties\":{\"n\":{\"type\":\"integer\"}},\"required\":[\"n\"]}";
        var pins = Pins(validatorInput: numeric);
        Assert.Empty(Check(Chain("{\"n\":\"{{nodes.extract.output.result.total}}\"}", withMap: false), pins));
        Assert.Empty(Check(Chain("{\"n\":3}", withMap: false), pins));
        Assert.Single(Check(Chain("{\"n\":\"three\"}", withMap: false), pins));
    }

    /// <summary>Schema-less agents are never checked, and a node whose pin did not resolve is left to the pin rules.</summary>
    [Fact]
    public void SchemaLessAgentAndMissingPin_AreNotChecked()
    {
        var pins = new Dictionary<Guid, ResolvedAgentPin>
        {
            [ValidatorVersion] = new(ValidatorVersion, ValidatorAgent, true, false, Array.Empty<ResolvedToolPin>(), 0, null, null),
        };
        Assert.Empty(Check(Chain("{\"anything\":1}", withMap: false), pins));
        Assert.Empty(PromotionGraphValidator.Validate(Chain("{\"anything\":1}", withMap: false), NoScopes, null).Where(i => i.Code == "AGENT_INPUT_MISMATCH"));
    }

    /// <summary>A mapping that is not valid JSON, not an object, nested too deep or with a malformed binding is TRANSFORM_MAPPING_INVALID with the path.</summary>
    [Theory]
    [InlineData("{not json", "Mapping")]
    [InlineData("[1]", "Mapping")]
    [InlineData("{\"a\":\"{{nodes.extract.output.}}\"}", "a")]
    [InlineData("{\"a\":\"{{nodes.extract.output.result + 1}}\"}", "a")]
    [InlineData("{\"a\":{\"b\":\"{{unknownroot.x}}\"}}", "a.b")]
    [InlineData("{\"a\":{\"$optional\":5}}", "a")]
    [InlineData("{\"a\":{\"$optional\":\"{{input.x}}\",\"other\":1}}", "a")]
    [InlineData("{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":{\"g\":{\"h\":{\"i\":1}}}}}}}}}", "a.b.c.d.e.f.g.h")]
    public void BadMapping_IsRefused(string mapping, string expectedField)
    {
        var graph = new WorkflowGraphDocument(
            "extract",
            new[] { Agent("extract", ExtractorAgent, ExtractorVersion, ("TaskInput", "x")), Transform("map", mapping), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
            new[] { Edge("extract", "map"), Edge("map", "end") });
        var issue = Assert.Single(Check(graph).Where(i => i.Code == "TRANSFORM_MAPPING_INVALID"));
        Assert.Equal("map", issue.NodeId);
        Assert.StartsWith(expectedField, issue.Field, StringComparison.Ordinal);
    }

    /// <summary>A mapping may read only nodes that run before it: a later node, itself and a missing node are BINDING_NODE_NOT_UPSTREAM.</summary>
    [Fact]
    public void MappingReadingANodeThatIsNotUpstream_IsRefused()
    {
        var mapping = "{\"a\":\"{{nodes.later.output.x}}\",\"b\":\"{{nodes.map.output.x}}\",\"c\":\"{{nodes.ghost.output.x}}\",\"ok\":\"{{nodes.extract.output.summary}}\",\"fromInput\":\"{{input.q}}\"}";
        var graph = new WorkflowGraphDocument(
            "extract",
            new[]
            {
                Agent("extract", ExtractorAgent, ExtractorVersion, ("TaskInput", "x")),
                Transform("map", mapping),
                new GraphNode("later", "terminal", null, new Dictionary<string, string>()),
            },
            new[] { Edge("extract", "map"), Edge("map", "later") });
        var issues = Check(graph).Where(i => i.Code == "BINDING_NODE_NOT_UPSTREAM").ToList();
        Assert.Equal(new[] { "a", "b", "c" }, issues.Select(i => i.Field!).OrderBy(f => f, StringComparer.Ordinal));
        Assert.All(issues, i => Assert.Equal("map", i.NodeId));
    }

    /// <summary>A declared output schema that the platform cannot enforce is TRANSFORM_OUTPUT_SCHEMA_INVALID; a good one is accepted.</summary>
    [Fact]
    public void TransformOutputSchema_MustBeUsable()
    {
        var bad = Chain(GoodValidatorBindings, mapOutputSchema: "{\"type\":\"object\",\"patternProperties\":{}}");
        Assert.Contains(Check(bad), i => i.Code == "TRANSFORM_OUTPUT_SCHEMA_INVALID" && i.NodeId == "map");
        Assert.Empty(Check(Chain(GoodValidatorBindings)));
    }

    /// <summary>A missing Mapping is the ordinary required-property issue, and an unknown-to-the-registry node type is still refused.</summary>
    [Fact]
    public void MissingMapping_IsARequiredPropertyIssue()
    {
        var graph = new WorkflowGraphDocument(
            "map",
            new[] { new GraphNode("map", "data.transform", "map", new Dictionary<string, string>()), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
            new[] { Edge("map", "end") });
        Assert.Contains(PromotionGraphValidator.Validate(graph, NoScopes), i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "map");
        Assert.DoesNotContain(PromotionGraphValidator.Validate(graph, NoScopes), i => i.Code == "UNKNOWN_NODE_TYPE");
    }

    /// <summary>At save time an oversized mapping or an unusable output schema is refused, while a half-typed mapping is not (autosave stores unfinished graphs).</summary>
    [Fact]
    public void SaveTime_BoundsAreEnforced_ButUnfinishedMappingsAreAccepted()
    {
        var validator = new DefaultGraphStructuralValidator();
        WorkflowGraphDocument GraphWith(params (string Key, string Value)[] properties) => new(
            "map",
            new[] { new GraphNode("map", "data.transform", "map", properties.ToDictionary(p => p.Key, p => p.Value)), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
            new[] { Edge("map", "end") });

        validator.Validate(GraphWith(("Mapping", "{\"a\": ")));
        validator.Validate(GraphWith(("Mapping", "{\"a\":1}"), ("OutputSchemaJson", ApContractFixtures.TransformOutputSchema)));

        var tooLarge = Assert.Throws<WorkflowGraphValidationException>(() => validator.Validate(GraphWith(("Mapping", "{\"a\":\"" + new string('x', 70_000) + "\"}"))));
        Assert.Contains("CONTRACT_PROPERTY_TOO_LARGE", tooLarge.Message, StringComparison.Ordinal);

        var badSchema = Assert.Throws<WorkflowGraphValidationException>(() => validator.Validate(GraphWith(("Mapping", "{}"), ("OutputSchemaJson", "{\"$ref\":\"https://evil.example/x\"}"))));
        Assert.Contains("INVALID_NODE_SCHEMA", badSchema.Message, StringComparison.Ordinal);
    }

    /// <summary>A graph cannot author the orchestrator-only resolved copies (S5), and a transform output schema holding a secret is refused (S7).</summary>
    [Theory]
    [InlineData("data.transform", "MappingResolved")]
    [InlineData("agent.invoke", "InputBindingsResolved")]
    [InlineData("data.transform", "InputBindingsResolved")]
    public void SaveTime_RefusesAuthoredResolvedCopies(string nodeType, string key)
    {
        var graph = new WorkflowGraphDocument(
            "n",
            new[] { new GraphNode("n", nodeType, "n", new Dictionary<string, string> { [key] = "{\"a\":1}" }), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
            new[] { Edge("n", "end") });
        var error = Assert.Throws<WorkflowGraphValidationException>(() => new DefaultGraphStructuralValidator().Validate(graph));
        Assert.Contains("RESERVED_NODE_PROPERTY", error.Message, StringComparison.Ordinal);
    }

    /// <summary>S7: a secret-like name or value in a data.transform OutputSchemaJson is refused with a masked path and never the value.</summary>
    [Fact]
    public void SaveTime_RefusesSecretLikeTransformOutputSchema()
    {
        var graph = new WorkflowGraphDocument(
            "map",
            new[]
            {
                new GraphNode("map", "data.transform", "map", new Dictionary<string, string>
                {
                    ["Mapping"] = "{}",
                    ["OutputSchemaJson"] = "{\"type\":\"object\",\"properties\":{\"apiKey\":{\"type\":\"string\",\"default\":\"sk-live-123456789\"}}}",
                }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[] { Edge("map", "end") });
        var error = Assert.Throws<WorkflowGraphValidationException>(() => new DefaultGraphStructuralValidator().Validate(graph));
        Assert.Contains("SCHEMA_SECRET_LIKE", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-123456789", error.Message, StringComparison.Ordinal);
    }
}
