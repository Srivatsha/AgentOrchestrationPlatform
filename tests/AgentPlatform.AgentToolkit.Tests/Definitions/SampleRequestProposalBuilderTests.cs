// File: SampleRequestProposalBuilderTests.cs
// Control W15 (pure part) of the connection wizard threat model: a sample request's PROPOSAL holds structure only. Proven here without any network:
//   * the path becomes a template ({p1} for a number, a UUID or a long hex segment) and the literal identifier is dropped;
//   * query parameters keep names and inferred types, never values;
//   * the response schema is a schema of TYPES (depth 5, 200 properties), keys sanitised (control, bidi and zero-width characters replaced) and every leased credential value or
//     secret-like key removed; a non-JSON, truncated or unparsable body gives no schema; a non-success status gives method, path and parameters only;
//   * no value of the URL or the response appears anywhere in the proposal text.
// SampleUrlRule: the pasted URL must be under the base URL (same origin, base path at a segment boundary, no userinfo, fragment, dot segment or backslash).
// ImportUrlRule: https only, no userinfo or fragment, allowed port and host, no private literal, no signed or credentialed link, content types on the allow-list.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Definitions;

/// <summary>Proposal builder, sample URL rule and import URL rule.</summary>
public sealed class SampleRequestProposalBuilderTests
{
    private static readonly BaseUrlPolicy Policy = new(false, false, AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty);

    /// <summary>Builds a proposal from a response body and returns it as JSON for assertions.</summary>
    private static JsonElement Build(string path, string body, string contentType = "application/json", bool truncated = false, string[]? scrub = null, string method = "GET") =>
        JsonDocument.Parse(SampleRequestProposalBuilder.Build(method, path, Encoding.UTF8.GetBytes(body), truncated, contentType, scrub ?? Array.Empty<string>())).RootElement.Clone();

    /// <summary>W15: the path is a template, the query keeps names and types, the response is a schema of types; no value survives.</summary>
    [Fact]
    public void ProposalHoldsNoValues()
    {
        var text = SampleRequestProposalBuilder.Build(
            "GET", "/vendors/12345/orders/3f2504e0-4f89-11d3-9a0c-0305e82c3301/files/0123456789abcdef0?page=2&ratio=0.5&active=true&q=SECRET-QUERY-VALUE",
            Encoding.UTF8.GetBytes("{\"items\":[{\"id\":42,\"name\":\"SECRET-RESPONSE-VALUE\",\"price\":9.5,\"ok\":true,\"note\":null}],\"total\":3}"), false, "application/json", Array.Empty<string>());

        foreach (var value in new[] { "12345", "3f2504e0", "0123456789abcdef0", "SECRET-QUERY-VALUE", "SECRET-RESPONSE-VALUE", "9.5" })
        {
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }

        var proposal = JsonDocument.Parse(text).RootElement;
        Assert.Equal("GET", proposal.GetProperty("method").GetString());
        Assert.Equal("/vendors/{p1}/orders/{p2}/files/{p3}", proposal.GetProperty("path").GetString());
        Assert.Equal(new[] { "p1:integer", "p2:string", "p3:string" }, proposal.GetProperty("pathParameters").EnumerateArray().Select(p => p.GetProperty("name").GetString() + ":" + p.GetProperty("type").GetString()).ToArray());
        Assert.Equal(new[] { "page:integer", "ratio:number", "active:boolean", "q:string" }, proposal.GetProperty("queryParameters").EnumerateArray().Select(p => p.GetProperty("name").GetString() + ":" + p.GetProperty("type").GetString()).ToArray());
        var item = proposal.GetProperty("responseSchema").GetProperty("properties").GetProperty("items").GetProperty("items").GetProperty("properties");
        Assert.Equal(new[] { "id:integer", "name:string", "price:number", "ok:boolean", "note:null" }, item.EnumerateObject().Select(p => p.Name + ":" + p.Value.GetProperty("type").GetString()).ToArray());
        Assert.Equal("integer", proposal.GetProperty("responseSchema").GetProperty("properties").GetProperty("total").GetProperty("type").GetString());
    }

    /// <summary>W15: keys are sanitised and scrubbed; a key that is a leased credential value or secret-like is dropped; hostile keys cannot inject control characters.</summary>
    [Fact]
    public void Keys_AreSanitised_AndScrubbed()
    {
        var proposal = Build("/x", "{\"leased-secret-123\":1,\"apiKey\":\"v\",\"ok\":1,\"a\\u0007b\":2,\"x\\u202eevil\":3}", scrub: new[] { "leased-secret-123" });

        var names = proposal.GetProperty("responseSchema").GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("ok", names);
        Assert.DoesNotContain("leased-secret-123", names);
        Assert.DoesNotContain("apiKey", names);
        Assert.Contains("a?b", names);
        Assert.Contains("x?evil", names);
        Assert.DoesNotContain("leased-secret-123", proposal.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>W15: no schema for a non-JSON, a truncated or an unparsable body; a HEAD or an empty body gives the structure only.</summary>
    [Theory]
    [InlineData("<html>x</html>", "text/html", false)]
    [InlineData("{\"a\":1}", "application/json", true)]
    [InlineData("{not json", "application/json", false)]
    [InlineData("", "application/json", false)]
    public void NoSchema_WhenTheBodyCannotBeTrusted(string body, string contentType, bool truncated)
    {
        var proposal = Build("/things?x=1", body, contentType, truncated);

        Assert.False(proposal.TryGetProperty("responseSchema", out _));
        Assert.Equal("/things", proposal.GetProperty("path").GetString());
    }

    /// <summary>W15: depth and property budgets: nesting deeper than 5 levels and more than 200 properties are cut.</summary>
    [Fact]
    public void Budgets_AreEnforced()
    {
        var deep = "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":1}}}}}}";
        var wide = "{" + string.Join(',', Enumerable.Range(0, 400).Select(i => "\"k" + i + "\":1")) + "}";

        var deepSchema = Build("/x", deep).GetProperty("responseSchema");
        var wideSchema = Build("/x", wide).GetProperty("responseSchema");

        Assert.False(deepSchema.GetProperty("properties").GetProperty("a").GetProperty("properties").GetProperty("b").GetProperty("properties").GetProperty("c").GetProperty("properties").GetProperty("d").TryGetProperty("properties", out _));
        Assert.Equal(200, wideSchema.GetProperty("properties").EnumerateObject().Count());
    }

    /// <summary>SampleUrlRule: the pasted URL is split into the path under the base URL; every other shape is refused.</summary>
    [Theory]
    [InlineData("https://api.example.test/v1/vendors?page=1", "https://api.example.test/v1", "/vendors?page=1")]
    [InlineData("https://API.example.test/v1/vendors/7", "https://api.example.test/v1", "/vendors/7")]
    [InlineData("https://api.example.test/v1", "https://api.example.test/v1", "/")]
    [InlineData("https://api.example.test/v1/", "https://api.example.test/v1/", "/")]
    [InlineData("https://api.example.test/anything", "https://api.example.test", "/anything")]
    [InlineData("https://api.example.test/v1x/vendors", "https://api.example.test/v1", null)]
    [InlineData("https://api.example.test/v2/vendors", "https://api.example.test/v1", null)]
    [InlineData("https://evil.example.test/v1/vendors", "https://api.example.test/v1", null)]
    [InlineData("https://api.example.test:8443/v1/vendors", "https://api.example.test/v1", null)]
    [InlineData("http://api.example.test/v1/vendors", "https://api.example.test/v1", null)]
    [InlineData("https://user:pw@api.example.test/v1/vendors", "https://api.example.test/v1", null)]
    [InlineData("https://api.example.test/v1/vendors#frag", "https://api.example.test/v1", null)]
    [InlineData("https://api.example.test/v1/../admin", "https://api.example.test/v1", null)]
    [InlineData("https://api.example.test/v1/a/./b", "https://api.example.test/v1", null)]
    [InlineData("https://api.example.test/v1\\vendors", "https://api.example.test/v1", null)]
    [InlineData("not a url", "https://api.example.test/v1", null)]
    [InlineData("", "https://api.example.test/v1", null)]
    public void SampleUrlRule_SplitsOnlyUnderTheBase(string sample, string baseUrl, string? expected) =>
        Assert.Equal(expected, SampleUrlRule.Split(sample, baseUrl));

    /// <summary>ImportUrlRule: acceptable and refused URLs with their stable codes; a signed or credentialed link is IMPORT_URL_SIGNED and the message never echoes the URL.</summary>
    [Theory]
    [InlineData("https://specs.example.test/openapi.json", null)]
    [InlineData("https://specs.example.test/openapi.yaml?version=2", null)]
    [InlineData("http://specs.example.test/openapi.json", "IMPORT_URL_INVALID")]
    // build-destination-simplification: no host list and no port list; another port, another host and a private address are accepted, the fixed protections still refuse.
    [InlineData("https://specs.example.test:8443/openapi.json", null)]
    [InlineData("https://other.example.test/openapi.json", null)]
    [InlineData("https://10.0.0.5/openapi.json", null)]
    [InlineData("https://127.0.0.1/openapi.json", "IMPORT_URL_INVALID")]
    [InlineData("https://169.254.169.254/openapi.json", "IMPORT_URL_INVALID")]
    [InlineData("https://user:pw@specs.example.test/openapi.json", "IMPORT_URL_INVALID")]
    [InlineData("https://specs.example.test/openapi.json#frag", "IMPORT_URL_INVALID")]
    [InlineData("ftp://specs.example.test/openapi.json", "IMPORT_URL_INVALID")]
    [InlineData("not a url", "IMPORT_URL_INVALID")]
    [InlineData("https://specs.example.test/o.json?X-Amz-Signature=abc123", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?x-amz-credential=AKIAIOSFODNN7EXAMPLE%2F2026", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?sig=abc", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?signature=abc", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?token=abc", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?code=abc", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?api_key=abc", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/o.json?v=AKIAIOSFODNN7EXAMPLE", "IMPORT_URL_SIGNED")]
    // WA-F07: a token in the PATH (pre-signed path styles) is refused too, plain and percent-encoded, in any segment; ordinary paths stay acceptable.
    [InlineData("https://specs.example.test/download/AKIAIOSFODNN7EXAMPLE/openapi.json", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/download/eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc_DEF-123/spec.json", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/%41KIAIOSFODNN7EXAMPLE/spec.json", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/v1/eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig/", "IMPORT_URL_SIGNED")]
    [InlineData("https://specs.example.test/docs/v1/openapi.json", null)]
    [InlineData("https://specs.example.test/api-specs/payments-service/2024-05/openapi.yaml", null)]
    public void ImportUrlRule_Codes(string url, string? expectedCode)
    {
        var result = ImportUrlRule.Check(url, Policy);

        Assert.Equal(expectedCode, result?.Code);
        if (result is { } refusal)
        {
            Assert.DoesNotContain("example.test", refusal.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>ImportUrlRule: only document content types are accepted (parameters like charset are ignored by the caller), and the host-only helper never returns a path or query.</summary>
    [Fact]
    public void ImportUrlRule_ContentTypes_AndHostOnly()
    {
        foreach (var ok in new[] { "application/json", "application/yaml", "application/x-yaml", "text/yaml", "text/x-yaml", "application/vnd.oai.openapi", "application/vnd.oai.openapi+json", "text/plain", "APPLICATION/JSON" })
        {
            Assert.True(ImportUrlRule.IsAllowedContentType(ok), ok);
        }

        foreach (var bad in new[] { "text/html", "application/octet-stream", "application/xml", "image/png", "", null })
        {
            Assert.False(ImportUrlRule.IsAllowedContentType(bad), bad ?? "null");
        }

        Assert.Equal("specs.example.test", ImportUrlRule.HostOnly("https://specs.example.test/secret/path?token=zzz"));
        Assert.Equal("specs.example.test:8443", ImportUrlRule.HostOnly("https://specs.example.test:8443/x"));
        Assert.Null(ImportUrlRule.HostOnly("not a url"));
    }
}
