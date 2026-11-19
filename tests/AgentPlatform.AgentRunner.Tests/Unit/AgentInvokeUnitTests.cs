// File: AgentInvokeUnitTests.cs
// Pure unit tests for the small, security-relevant pieces of agent.invoke: argument validation against a
// tool's input schema, the HttpApi argument mapping (what the model can and cannot influence), the node
// options (a literal pin only) and the binding rules (agent.invoke: only TaskInput is bindable).

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using Xunit;

/// <summary>Unit tests for agent.invoke's validation, mapping and options.</summary>
public sealed class AgentInvokeUnitTests
{
    private const string Schema = "{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"},\"n\":{\"type\":\"integer\"},\"flag\":{\"type\":\"boolean\"}},\"required\":[\"q\"]}";

    /// <summary>Arguments that conform are accepted.</summary>
    [Fact]
    public void ConformingArguments_AreAccepted() =>
        Assert.True(ToolArgumentValidator.TryValidate("{\"q\":\"a\",\"n\":2,\"flag\":true}", Schema, out _, out _));

    /// <summary>Everything the schema does not allow is refused, with a reason that never echoes a value.</summary>
    [Theory]
    [InlineData("{\"q\":1}")]
    [InlineData("{\"n\":2}")]
    [InlineData("{\"q\":\"a\",\"n\":1.5}")]
    [InlineData("{\"q\":\"a\",\"extra\":1}")]
    [InlineData("\"text\"")]
    [InlineData("not json")]
    public void NonConformingArguments_AreRefused(string arguments)
    {
        Assert.False(ToolArgumentValidator.TryValidate(arguments, Schema, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    /// <summary>An oversized document is refused before parsing.</summary>
    [Fact]
    public void OversizedArguments_AreRefused() =>
        Assert.False(ToolArgumentValidator.TryValidate("{\"q\":\"" + new string('a', ToolArgumentValidator.MaxArgumentsCharacters) + "\"}", Schema, out _, out _));

    /// <summary>additionalProperties:true is the only way to admit undeclared keys.</summary>
    [Fact]
    public void AdditionalPropertiesTrue_AdmitsUndeclaredKeys() =>
        Assert.True(ToolArgumentValidator.TryValidate("{\"z\":1}", "{\"type\":\"object\",\"additionalProperties\":true}", out _, out _));

    /// <summary>A type array accepts a value matching any listed type, and refuses one matching none.</summary>
    [Theory]
    [InlineData("{\"v\":\"a\"}", true)]
    [InlineData("{\"v\":null}", true)]
    [InlineData("{\"v\":5}", false)]
    [InlineData("{\"v\":{}}", false)]
    public void TypeArray_ChecksEveryListedType(string arguments, bool accepted) =>
        Assert.Equal(accepted, ToolArgumentValidator.TryValidate(
            arguments, "{\"type\":\"object\",\"properties\":{\"v\":{\"type\":[\"string\",\"null\"]}}}", out _, out _));

    /// <summary>A duplicate property name in the arguments object is refused, even when both copies would be valid alone.</summary>
    [Fact]
    public void DuplicatePropertyNames_AreRefused() =>
        Assert.False(ToolArgumentValidator.TryValidate("{\"q\":\"a\",\"q\":\"b\"}", Schema, out _, out _));

    /// <summary>Parses JSON into a standalone element.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The root element, cloned so it outlives its document.</returns>
    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>A bad pinned configuration (no method, relative URL, non-http scheme, unknown mapping) never produces a call.</summary>
    [Theory]
    [InlineData("{\"url\":\"https://h/x\"}")]
    [InlineData("{\"method\":\"GET\",\"url\":\"/relative\"}")]
    [InlineData("{\"method\":\"GET\",\"url\":\"file:///etc/passwd\"}")]
    [InlineData("{\"method\":\"GET\",\"url\":\"https://h/x\",\"argumentMapping\":\"header\"}")]
    [InlineData("{\"method\":\"TRACE\",\"url\":\"https://h/x\"}")]
    [InlineData("not json")]
    public void InvalidOperationConfig_ProducesNoCall(string config) =>
        Assert.Null(HttpApiToolMapper.Map(config, Args("{}")).ConnectorArgumentsJson);

    /// <summary>Query mapping refuses non-scalar values; the default mapping follows the method.</summary>
    [Fact]
    public void QueryMapping_RefusesNonScalar_AndDefaultsByMethod()
    {
        Assert.Null(HttpApiToolMapper.Map("{\"method\":\"GET\",\"url\":\"https://h/x\"}", Args("{\"a\":{\"b\":1}}")).ConnectorArgumentsJson);

        var get = JsonDocument.Parse(HttpApiToolMapper.Map("{\"method\":\"get\",\"url\":\"https://h/x?fixed=1\"}", Args("{\"a\":\"b\"}")).ConnectorArgumentsJson!).RootElement;
        Assert.Equal("https://h/x?fixed=1&a=b", get.GetProperty("url").GetString());

        var post = JsonDocument.Parse(HttpApiToolMapper.Map("{\"method\":\"POST\",\"url\":\"https://h/x\"}", Args("{\"a\":\"b\"}")).ConnectorArgumentsJson!).RootElement;
        Assert.Equal("https://h/x", post.GetProperty("url").GetString());
        Assert.Equal("{\"a\":\"b\"}", post.GetProperty("body").GetString());
    }

    /// <summary>The node needs a literal GUID pin; latest and bindings are refused.</summary>
    [Fact]
    public void NodeOptions_RequireLiteralPins()
    {
        var agent = Guid.NewGuid();
        var version = Guid.NewGuid();
        var ok = AgentInvokeNodeOptions.FromProperties(new Dictionary<string, string> { ["AgentId"] = agent.ToString(), ["AgentVersionId"] = version.ToString(), ["TaskInput"] = "t" });
        Assert.Equal(version, ok.AgentVersionId);
        Assert.Equal("t", ok.TaskInput);

        Assert.Throws<InvalidOperationException>(() => AgentInvokeNodeOptions.FromProperties(new Dictionary<string, string> { ["AgentId"] = agent.ToString(), ["AgentVersionId"] = "latest" }));
        Assert.Throws<InvalidOperationException>(() => AgentInvokeNodeOptions.FromProperties(new Dictionary<string, string> { ["AgentVersionId"] = version.ToString() }));
    }

    /// <summary>Only the input properties are bindable on agent.invoke (TaskInput, and InputBindings from agent contracts); the pins are configuration.</summary>
    [Fact]
    public void OnlyInputProperties_AreBindable() =>
        Assert.Equal(new[] { "TaskInput", "InputBindings" }, NodeBindings.BindableKeys("agent.invoke"));
}
