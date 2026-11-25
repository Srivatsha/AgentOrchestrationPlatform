// File: BrowserSchemaDerivationTests.cs
// No-database test of the model-visible schema of a browser tool (build-starter-agents phase 2 found that an unfixed type_into could not be published): secureTextRef is never
// in the schema the model sees, fixed or not, because the runtime refuses it from arguments; the other properties stay.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Derivation of the browser tool schema.</summary>
public sealed class BrowserSchemaDerivationTests
{
    private const string TypeInto =
        "{\"type\":\"object\",\"required\":[\"target\"],\"properties\":{\"target\":{\"type\":\"object\"},\"text\":{\"type\":\"string\"},"
        + "\"secureTextRef\":{\"type\":\"object\",\"properties\":{\"credentialAsset\":{\"type\":\"string\"}}}}}";

    /// <summary>An unfixed type_into keeps target and text but never exposes secureTextRef to the model (so its stored schema passes the publish-time secret scan).</summary>
    [Fact]
    public void UnfixedTypeInto_DoesNotExposeSecureTextRef()
    {
        var schema = JsonNode.Parse(BrowserToolRules.DeriveSchema(TypeInto, new HashSet<string>(StringComparer.Ordinal)))!;

        var names = schema["properties"]!.AsObject().Select(p => p.Key).ToArray();
        Assert.Equal(new[] { "target", "text" }, names);
        Assert.Empty(AgentPlatform.AgentCatalog.Domain.Rules.SecretLikeContent.FindPaths(schema.ToJsonString()));
    }

    /// <summary>A fixed secure reference still removes text as well.</summary>
    [Fact]
    public void FixedSecureRef_RemovesTextAndTheReference()
    {
        var schema = JsonNode.Parse(BrowserToolRules.DeriveSchema(TypeInto, new HashSet<string>(StringComparer.Ordinal) { "secureTextRef" }))!;

        Assert.Equal(new[] { "target" }, schema["properties"]!.AsObject().Select(p => p.Key).ToArray());
    }
}
