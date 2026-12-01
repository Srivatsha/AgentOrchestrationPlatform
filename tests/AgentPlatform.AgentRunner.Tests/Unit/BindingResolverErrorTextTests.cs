// File: BindingResolverErrorTextTests.cs
// build-scale-baseline revision 1: pins, character for character, every author-visible error BindingResolver produces now that resolution goes through a BindingParseCache, and proves the
// documents of a resolution are disposed on the error paths too. The expected strings were read from the pre-change source (git show 4de66c36:
// src/AgentRunner/AgentPlatform.AgentRunner.Application/Bindings/BindingResolver.cs, the error assignment lines) and are written out here in full, not rebuilt from the production code.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using Xunit;

/// <summary>Error-text and disposal tests for <see cref="BindingResolver"/> with the parse cache.</summary>
public sealed class BindingResolverErrorTextTests
{
    /// <summary>Builds a scope from node outputs (retained as the orchestrator retains them), an optional input, assets and a loop frame.</summary>
    private static BindingScope Scope(string? input = null, (string Id, string? Json)[]? outputs = null, (string Name, AssetBindingValue Value)[]? assets = null, LoopFrame? loop = null) => new(
        input,
        (outputs ?? Array.Empty<(string, string?)>()).ToDictionary(o => o.Id, o => BindingResolver.Retain(o.Json), StringComparer.Ordinal),
        (assets ?? Array.Empty<(string, AssetBindingValue)>()).ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal),
        loop);

    /// <summary>Each error branch, with the text exactly as it was before the cache existed.</summary>
    public static IEnumerable<object?[]> ErrorCases()
    {
        var oversizedValue = "{\"x\":\"" + new string('a', BindingResolver.MaxResolvedValueBytes + 10) + "\"}";
        var tooLargeOutput = "{\"x\":\"" + new string('b', BindingResolver.MaxRetainedOutputBytes) + "\"}";
        var tooLargeBytes = System.Text.Encoding.UTF8.GetByteCount(tooLargeOutput);

        yield return new object?[] { "not json", "{{nodes.a.output.x}}", Scope(outputs: new[] { ("a", (string?)"plain text") }),
            "{{nodes.a.output.x}}: 'nodes.a.output' is text that is not JSON, so it has no 'x'." };
        yield return new object?[] { "not json, index step", "{{nodes.a.output[2]}}", Scope(outputs: new[] { ("a", (string?)"plain text") }),
            "{{nodes.a.output[2]}}: 'nodes.a.output' is text that is not JSON, so it has no '[2]'." };
        yield return new object?[] { "is null", "{{nodes.a.output.x}}", Scope(outputs: new[] { ("a", (string?)"{\"x\":null}") }),
            "{{nodes.a.output.x}}: 'nodes.a.output.x' is null." };
        yield return new object?[] { "over-size value", "{{nodes.a.output.x}}", Scope(outputs: new[] { ("a", (string?)oversizedValue) }),
            "{{nodes.a.output.x}}: the value is larger than 65536 bytes and cannot be inserted into a property." };
        yield return new object?[] { "no input payload", "{{input.x}}", Scope(input: null),
            "{{input.x}}: the workflow run has no input payload." };
        yield return new object?[] { "has not run yet", "{{nodes.ghost.output.x}}", Scope(),
            "{{nodes.ghost.output.x}}: node 'ghost' has not run yet on this path (or does not exist), so it has no output to read." };
        yield return new object?[] { "credential asset", "{{assets.Key}}", Scope(assets: new[] { ("Key", new AssetBindingValue(AssetBindingKind.Credential, null)) }),
            "{{assets.Key}}: 'Key' is a credential asset. Credentials are never inserted into values; select it as a node's credential scope instead." };
        yield return new object?[] { "missing asset", "{{assets.Nope}}", Scope(),
            "{{assets.Nope}}: no asset named 'Nope' exists for this project or tenant." };
        yield return new object?[] { "output too large to retain", "{{nodes.a.output.x}}", Scope(outputs: new[] { ("a", (string?)tooLargeOutput) }),
            "{{nodes.a.output.x}}: node 'a' produced " + tooLargeBytes + " bytes, above the 262144-byte limit for outputs that later nodes can reference." };
        yield return new object?[] { "node produced no output", "{{nodes.a.output.x}}", Scope(outputs: new[] { ("a", (string?)null) }),
            "{{nodes.a.output.x}}: node 'a' produced no output." };
        yield return new object?[] { "item outside a loop", "{{item.x}}", Scope(),
            "{{item.x}}: 'item' is only available inside the body of a for-each node." };
        yield return new object?[] { "index outside a loop", "{{index}}", Scope(),
            "{{index}}: 'index' is only available inside the body of a for-each node." };
        yield return new object?[] { "no property", "{{nodes.a.output.y}}", Scope(outputs: new[] { ("a", (string?)"{\"x\":1}") }),
            "{{nodes.a.output.y}}: 'nodes.a.output' has no property 'y'." };
        yield return new object?[] { "no element", "{{nodes.a.output[3]}}", Scope(outputs: new[] { ("a", (string?)"[1,2]") }),
            "{{nodes.a.output[3]}}: 'nodes.a.output' has no element [3]." };
    }

    /// <summary>TryResolveText returns the pre-change text for every error branch, both with a private cache and with a caller's cache.</summary>
    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void TryResolveText_ErrorText_IsUnchanged(string name, string template, BindingScope scope, string expected)
    {
        Assert.False(BindingResolver.TryResolveText(template, scope, out _, out var privateError), name);
        Assert.Equal(expected, privateError);

        using var cache = new BindingParseCache();
        Assert.False(BindingResolver.TryResolveText(template, scope, encode: null, out _, out var sharedError, cache), name);
        Assert.Equal(expected, sharedError);
    }

    /// <summary>TryResolveJson (the single-reference path) returns the same text for every error branch.</summary>
    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void TryResolveJson_ErrorText_IsUnchanged(string name, string template, BindingScope scope, string expected)
    {
        Assert.False(BindingResolver.TryResolveJson(template, scope, out _, out var error), name);
        Assert.Equal(expected, error);
    }

    /// <summary>Runs <paramref name="act"/> while recording every cache created on this thread, then returns them.</summary>
    private static List<BindingParseCache> Observe(Action act)
    {
        var created = new List<BindingParseCache>();
        BindingParseCache.OnCreatedForTests = created.Add;
        try
        {
            act();
        }
        finally
        {
            BindingParseCache.OnCreatedForTests = null;
        }

        return created;
    }

    /// <summary>When a later reference fails after earlier ones parsed documents, the private cache is still disposed (use after dispose throws).</summary>
    [Fact]
    public void ErrorReturnMidResolution_DisposesTheDocuments()
    {
        var scope = Scope(outputs: new[] { ("a", (string?)"{\"x\":1,\"body\":\"{\\\"k\\\":2}\"}") });
        var error = string.Empty;

        var caches = Observe(() => Assert.False(BindingResolver.TryResolveText("{{nodes.a.output.x}} {{nodes.a.output.body.k}} {{nodes.a.output.missing}}", scope, out _, out error)));

        Assert.Equal("{{nodes.a.output.missing}}: 'nodes.a.output' has no property 'missing'.", error);
        var cache = Assert.Single(caches);
        Assert.Throws<ObjectDisposedException>(() => cache.ParseRoot("{}"));
        Assert.Equal(0, cache.DocumentCount);
    }

    /// <summary>The internal JsonException (a text that is not JSON met mid-walk) is reported as an error and leaves the private cache disposed, on the text and the JSON paths.</summary>
    [Fact]
    public void JsonExceptionMidResolution_DisposesTheDocuments()
    {
        var scope = Scope(outputs: new[] { ("a", (string?)"{\"x\":1,\"body\":\"not json\"}") });
        var textError = string.Empty;
        var jsonError = string.Empty;

        var caches = Observe(() =>
        {
            Assert.False(BindingResolver.TryResolveText("{{nodes.a.output.x}}{{nodes.a.output.body.k}}", scope, out _, out textError));
            Assert.False(BindingResolver.TryResolveJson("{{nodes.a.output.body.k}}", scope, out _, out jsonError));
        });

        Assert.Equal("{{nodes.a.output.body.k}}: 'nodes.a.output.body' is text that is not JSON, so it has no 'k'.", textError);
        Assert.Equal(textError, jsonError);
        Assert.Equal(2, caches.Count);
        Assert.All(caches, c => Assert.Throws<ObjectDisposedException>(() => c.ParseRoot("{}")));
    }

    /// <summary>A JsonException escaping the cache itself does not stop disposal: the documents parsed before it are released when the cache is disposed, and a retained element then refuses to be read.</summary>
    [Fact]
    public void CacheThrowingJsonException_StillDisposesEarlierDocuments()
    {
        JsonElement retained;
        var cache = new BindingParseCache();
        try
        {
            retained = cache.ParseRoot("{\"a\":1}");
            Assert.ThrowsAny<JsonException>(() => cache.ParseContent("{not json"));
        }
        finally
        {
            cache.Dispose();
        }

        Assert.Throws<ObjectDisposedException>(() => retained.GetRawText());
        Assert.Throws<ObjectDisposedException>(() => cache.ParseContent("1"));
    }

    /// <summary>A caller-supplied cache is NOT disposed by the resolver (the caller owns it), so its elements stay valid across several calls until the caller disposes it.</summary>
    [Fact]
    public void CallerSuppliedCache_IsLeftOpenForTheCaller()
    {
        var scope = Scope(outputs: new[] { ("a", (string?)"{\"x\":1}") });
        using var cache = new BindingParseCache();

        var first = string.Empty;
        var again = string.Empty;
        var created = Observe(() =>
        {
            Assert.True(BindingResolver.TryResolveText("{{nodes.a.output.x}}", scope, encode: null, out first, out _, cache));
            Assert.False(BindingResolver.TryResolveText("{{nodes.a.output.y}}", scope, encode: null, out _, out _, cache));
            Assert.True(BindingResolver.TryResolveText("{{nodes.a.output.x}}", scope, encode: null, out again, out _, cache));
        });

        Assert.Equal("1", first);
        Assert.Equal("1", again);
        Assert.Equal(1, cache.ParseCount);
        Assert.Empty(created);
    }
}
