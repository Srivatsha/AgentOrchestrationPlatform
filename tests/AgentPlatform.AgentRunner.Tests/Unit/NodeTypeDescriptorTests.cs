// File: NodeTypeDescriptorTests.cs
// Guards the node type descriptor catalog (build-connector-operations-catalog), the one server source of truth served by
// GET /api/v1/node-types:
//   * every INodeExecutor the real composition root registers has a descriptor, every orchestrator-handled control node type
//     (ControlNodeTypes) has one, and every descriptor has an executor or a control type behind it;
//   * a property's Bindable flag equals NodeBindings.BindableKeys, so documentation cannot promise a binding the Runner ignores;
//   * the property names a descriptor lists include every key the executors' Options classes read;
//   * the catalog is deterministic and its entries are complete;
//   * the list is exported to frontend/console/src/features/studio/nodeTypes.server.json, and this test fails when the committed
//     file is stale. To regenerate after changing the catalog, run this test with NODE_TYPE_FIXTURE_UPDATE=1.
// The Studio parity test (frontend) reads that same file.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.NodeTypes;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Descriptor parity, completeness and fixture tests; see the file header.</summary>
public sealed class NodeTypeDescriptorTests
{
    /// <summary>Every public const string of ControlNodeTypes, read by reflection so a new control type cannot be forgotten here.</summary>
    private static readonly string[] ControlTypes = typeof(ControlNodeTypes)
        .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
        .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();

    /// <summary>Reads the node type each registered executor handles from its public NodeType constant.</summary>
    /// <returns>Executor type name to node type key, for every executor the real composition registers.</returns>
    private static Dictionary<string, string> RegisteredExecutorTypes()
    {
        using var provider = BuildProvider(BuildConfiguration("http://localhost:1"));
        var result = new Dictionary<string, string>();
        foreach (var executor in provider.GetServices<INodeExecutor>())
        {
            var field = executor.GetType().GetField("NodeType", BindingFlags.Public | BindingFlags.Static);
            Assert.True(field is not null, $"{executor.GetType().Name} has no public NodeType constant, so its node type cannot be matched to a descriptor.");
            var key = (string)field!.GetRawConstantValue()!;
            Assert.True(executor.CanHandle(key), $"{executor.GetType().Name} does not handle its own NodeType '{key}'.");
            result[executor.GetType().Name] = key;
        }

        return result;
    }

    /// <summary>Every registered executor and every control node type has a descriptor, and every descriptor is backed by one of them.</summary>
    [Fact]
    public void EveryRegisteredExecutorAndControlType_HasADescriptor_AndEveryDescriptorHasAnExecutor()
    {
        var executorKeys = RegisteredExecutorTypes();
        var implemented = executorKeys.Values.Concat(ControlTypes).ToList();
        Assert.Equal(implemented.Count, implemented.Distinct().Count());

        var described = NodeTypeDescriptorCatalog.All().Select(d => d.Key).ToList();
        Assert.Equal(described.Count, described.Distinct(StringComparer.Ordinal).Count());

        Assert.Empty(implemented.Except(described));
        Assert.Empty(described.Except(implemented));
        Assert.Equal(21, described.Count);
    }

    /// <summary>A descriptor says "Orchestration" exactly for the control node types, and "Activity" for every type an executor runs.</summary>
    [Fact]
    public void ExecutionModel_MatchesWhoRunsTheNode()
    {
        var executorKeys = RegisteredExecutorTypes().Values.ToHashSet();
        foreach (var descriptor in NodeTypeDescriptorCatalog.All())
        {
            var expected = ControlNodeTypes.IsOrchestrationHandled(descriptor.Key) ? "Orchestration" : "Activity";
            Assert.Equal(expected, descriptor.ExecutionModel);
            Assert.Equal(expected == "Activity", executorKeys.Contains(descriptor.Key));
        }
    }

    /// <summary>The Bindable flag of every property equals the Runner's NodeBindings table, in both directions.</summary>
    [Fact]
    public void BindableFlags_EqualNodeBindingsBindableKeys()
    {
        foreach (var descriptor in NodeTypeDescriptorCatalog.All())
        {
            var documented = descriptor.Properties.Where(p => p.Bindable).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            var enforced = NodeBindings.BindableKeys(descriptor.Key).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Assert.Equal(enforced, documented);
        }
    }

    /// <summary>Every property key the executors and the orchestrator read from a node's Properties bag is documented.</summary>
    [Fact]
    public void Descriptors_ListEveryPropertyTheRunnerReads()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["toolkit.http"] = new[] { "Url", "Method", "Body", "ConnectorType", "ConnectorOperationKey", "ScopeName" },
            ["harness.turn"] = new[] { "SystemInstructions", "TaskInput", "ComplexityHint", "MaxContextTokens", "ReservedForCompletionTokens" },
            ["agent.invoke"] = new[] { "AgentId", "AgentVersionId", "TaskInput", "InputBindings" },
            ["tool.run"] = new[] { "ToolId", "ToolVersionId", "Arguments", "MaxRecords" },
            ["file.read_table"] = new[] { "ArtifactId", "Format", "Sheet", "HeaderRow", "Delimiter", "Encoding", "ColumnTypes", "DecimalSeparator", "DateFormat", "Columns", "MaxRows", "IfMoreRows", "OnBadRow", "SkipEmptyRows" },
            ["email.send"] = new[] { "ConnectionId", "To", "Subject", "Body", "Attachment", "Cc", "Bcc", "ReplyTo", "Format" },
            ["queue.add_item"] = new[] { "QueueId", "Content", "Reference", "BatchId" },
            ["queue.read_items"] = new[] { "QueueId", "Status", "BatchId", "CreatedFrom", "CreatedTo", "SinceHours", "MaxItems", "IfMoreItems", "IncludeContent" },
            ["notify.webhook"] = new[] { "WebhookUrl", "Message", "Title" },
            ["decision"] = new[] { "Field", "Operator", "ExpectedValue" },
            ["approval.human"] = new[] { "AssigneeRule", "SlaWindowMinutes" },
            ["wait.timer"] = new[] { "Duration", "Unit" },
            ["parallel.fork"] = Array.Empty<string>(),
            ["parallel.join"] = Array.Empty<string>(),
            ["loop.foreach"] = new[] { "Source", "Path", "MaxItems" },
            ["workflow.call"] = new[] { "TargetWorkflowId" },
            ["transform.set"] = new[] { "Fields", "Mode" },
            ["data.transform"] = new[] { "Mapping", "OutputSchemaJson" },
            ["transform.calculate"] = new[] { "Values" },
            ["agent.router"] = new[] { "AgentId", "AgentVersionId", "TaskInput", "Lines", "FallbackLine", "TimeoutSeconds" },
            ["terminal"] = new[] { "Outcome", "Result" },
        };
        Assert.Equal(expected.Keys.OrderBy(k => k, StringComparer.Ordinal), NodeTypeDescriptorCatalog.All().Select(d => d.Key).OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (key, names) in expected)
        {
            var documented = NodeTypeDescriptorCatalog.Find(key)!.Properties.Select(p => p.Name).ToList();
            Assert.Empty(names.Except(documented));
        }
    }

    /// <summary>Every descriptor is complete: text present, enums have values, defaults are allowed values, the example uses documented properties.</summary>
    [Fact]
    public void Descriptors_AreComplete()
    {
        foreach (var d in NodeTypeDescriptorCatalog.All())
        {
            Assert.False(string.IsNullOrWhiteSpace(d.DisplayName), d.Key);
            Assert.Contains(d.Category, new[] { "action", "decision", "human", "control" });
            Assert.Contains(d.Group, new[] { "Actions", "Logic", "Human", "Flow control" });
            Assert.False(string.IsNullOrWhiteSpace(d.Description), d.Key);
            Assert.False(string.IsNullOrWhiteSpace(d.Behaviour.Retry), d.Key);
            Assert.False(string.IsNullOrWhiteSpace(d.Behaviour.Failure), d.Key);
            Assert.False(string.IsNullOrWhiteSpace(d.Example.Title), d.Key);
            var names = d.Properties.Select(p => p.Name).ToList();
            Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
            foreach (var p in d.Properties)
            {
                Assert.False(string.IsNullOrWhiteSpace(p.Description), $"{d.Key}.{p.Name}");
                Assert.Contains(p.Type, new[] { "string", "number", "enum" });
                Assert.Contains(p.Role, new[] { "input", "config" });
                Assert.Equal(p.Type == "enum", p.AllowedValues is { Count: > 0 });
                if (p.DefaultValue is not null && p.AllowedValues is not null)
                {
                    Assert.Contains(p.DefaultValue, p.AllowedValues);
                }

                if (p.Bindable)
                {
                    Assert.Equal("input", p.Role);
                }
            }

            Assert.All(d.Example.Properties.Keys, key => Assert.True(names.Contains(key) || key is "MaxAttempts" or "BackoffSeconds" or "TimeoutSeconds", $"{d.Key} example uses undocumented {key}"));
            Assert.All(d.Outputs, o => Assert.False(string.IsNullOrWhiteSpace(o.Description)));
            if (d.Behaviour.RetrySupported)
            {
                Assert.Contains("MaxAttempts", d.Behaviour.Retry);
            }
        }
    }

    /// <summary>ContinueOnFailure is offered on exactly the action-type steps (build-run-failure-status) and on nothing else.</summary>
    [Fact]
    public void ContinueOnFailure_IsOnExactlyTheActionSteps()
    {
        var expected = new[] { "agent.invoke", "email.send", "file.read_table", "harness.turn", "notify.webhook", "tool.run", "toolkit.http", "workflow.call" };
        var actual = NodeTypeDescriptorCatalog.All()
            .Where(d => d.Properties.Any(p => p.Name == NodeTypeDescriptorCatalog.ContinueOnFailureKey))
            .Select(d => d.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, actual);
        Assert.All(expected, key => Assert.True(NodeTypeDescriptorCatalog.OffersContinueOnFailure(key)));
        foreach (var excluded in new[] { "decision", "approval.human", "wait.timer", "parallel.fork", "parallel.join", "loop.foreach", "transform.set", "data.transform", "terminal" })
        {
            Assert.False(NodeTypeDescriptorCatalog.OffersContinueOnFailure(excluded), excluded);
        }

        var property = NodeTypeDescriptorCatalog.Find("toolkit.http")!.Properties.Single(p => p.Name == NodeTypeDescriptorCatalog.ContinueOnFailureKey);
        Assert.False(property.Bindable);
        Assert.Equal("config", property.Role);
        Assert.Equal("false", property.DefaultValue);
    }

    /// <summary>The key the descriptor names is the key the orchestration reads.</summary>
    [Fact]
    public void ContinueOnFailureKey_MatchesTheOrchestration() =>
        Assert.Equal(AgentPlatform.AgentRunner.Infrastructure.Orchestration.WorkflowOrchestration.ContinueOnFailureKey, NodeTypeDescriptorCatalog.ContinueOnFailureKey);

    /// <summary>No example holds anything secret-looking: a node's properties are never a place for a credential.</summary>
    [Fact]
    public void Examples_HoldNoSecrets()
    {
        foreach (var d in NodeTypeDescriptorCatalog.All())
        {
            foreach (var (key, value) in d.Example.Properties)
            {
                Assert.DoesNotMatch("(?i)(password|secret|token|apikey|api_key|bearer )", key + "=" + value);
            }
        }
    }

    /// <summary>Two reads of the catalog are identical, and the serialized form is identical too (deterministic, replay-safe).</summary>
    [Fact]
    public void Catalog_IsDeterministic()
    {
        Assert.Same(NodeTypeDescriptorCatalog.All(), NodeTypeDescriptorCatalog.All());
        Assert.Equal(Serialize(), Serialize());
        Assert.Equal(NodeTypeDescriptorCatalog.All().Count, new StaticNodeTypeCatalog().GetAll().Count);
    }

    /// <summary>The committed Studio fixture equals the catalog. Set NODE_TYPE_FIXTURE_UPDATE=1 to rewrite it.</summary>
    [Fact]
    public void CommittedFixture_EqualsTheCatalog()
    {
        var path = FixturePath();
        var expected = Serialize();
        if (Environment.GetEnvironmentVariable("NODE_TYPE_FIXTURE_UPDATE") == "1")
        {
            File.WriteAllText(path, expected, new System.Text.UTF8Encoding(false));
        }

        Assert.True(File.Exists(path), $"{path} is missing. Run this test once with NODE_TYPE_FIXTURE_UPDATE=1.");
        var actual = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(actual == expected, "frontend/console/src/features/studio/nodeTypes.server.json is stale. Regenerate it by running this test with NODE_TYPE_FIXTURE_UPDATE=1, then commit the file.");
    }

    /// <summary>Serializes the catalog the way the fixture stores it: camelCase, indented, LF line endings, readable text.</summary>
    /// <returns>The JSON text ending with one newline.</returns>
    private static string Serialize()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        return JsonSerializer.Serialize(NodeTypeDescriptorCatalog.All(), options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    /// <summary>Finds the fixture file by walking up from the test binary to the solution folder.</summary>
    /// <returns>The absolute path of frontend/console/src/features/studio/nodeTypes.server.json.</returns>
    private static string FixturePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "frontend", "console", "src", "features", "studio", "nodeTypes.server.json");
    }
}
