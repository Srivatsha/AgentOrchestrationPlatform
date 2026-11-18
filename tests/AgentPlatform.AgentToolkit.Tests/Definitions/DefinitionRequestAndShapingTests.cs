// File: DefinitionRequestAndShapingTests.cs
// Pure-code tests of the definition path's request builder and result shaping (build-connector-framework; controls C30, C31, C34, C36). No network and
// no database: the builder and the shaper are engine-neutral and do no I/O. The claims about data (artifact rows, the real HTTP engine) are proved in
// DefinitionEngineTests and in the Runner's DefinitionToolRuntimeTests against the real implementations.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Definitions;

/// <summary>Request builder and result shaping.</summary>
public sealed class DefinitionRequestAndShapingTests
{
    private const string Base = "https://api.example.test/v1";

    private static ManifestOperation Operation(string path = "/users/{id}", params ManifestParameter[] parameters) =>
        new("get_user", "Get user", "Users", "One user.", "GET", path, string.Empty, parameters, null, null, null, null);

    private static ManifestParameter P(string name, string location = "path", string type = "string", bool required = true, int? maxLength = null, string? pattern = null, string[]? allowed = null) =>
        new(name, location, type, required, null, allowed, maxLength, pattern);

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>C30: an undeclared key (including headers, body and identity fields), a missing required key, a wrong type, a value outside the enum, over maxLength or off the pattern are each refused.</summary>
    [Theory]
    [InlineData("{\"id\":\"1\",\"extra\":\"x\"}")]
    [InlineData("{\"id\":\"1\",\"headers\":{\"Host\":\"evil\"}}")]
    [InlineData("{\"id\":\"1\",\"body\":\"{}\"}")]
    [InlineData("{\"id\":\"1\",\"tenantId\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{}")]
    [InlineData("{\"id\":5}")]
    [InlineData("[1]")]
    public void UndeclaredAndMalformedArguments_AreRefused(string arguments)
    {
        var built = DefinitionRequestBuilder.Build(Base, Operation(parameters: P("id")), Args(arguments));
        Assert.False(built.IsOk);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, built.ErrorCode);
    }

    /// <summary>C30: enum, maxLength and NonBacktracking pattern are enforced on the model's values; a catastrophic pattern cannot hang the call.</summary>
    [Fact]
    public void EnumLengthAndPattern_AreEnforced()
    {
        var op = Operation("/users/{id}", P("id", maxLength: 5, pattern: "^[a-z]+$"), P("region", "query", required: false, allowed: new[] { "\"eu\"", "\"us\"" }));
        Assert.True(DefinitionRequestBuilder.Build(Base, op, Args("{\"id\":\"abc\",\"region\":\"eu\"}")).IsOk);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, DefinitionRequestBuilder.Build(Base, op, Args("{\"id\":\"abcdef\"}")).ErrorCode);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, DefinitionRequestBuilder.Build(Base, op, Args("{\"id\":\"ABC\"}")).ErrorCode);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, DefinitionRequestBuilder.Build(Base, op, Args("{\"id\":\"abc\",\"region\":\"asia\"}")).ErrorCode);

        var evil = Operation("/users/{id}", P("id", maxLength: 1024, pattern: "^(a+)+$"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _ = DefinitionRequestBuilder.Build(Base, evil, Args("{\"id\":\"" + new string('a', 1000) + "!\"}"));
        Assert.True(clock.ElapsedMilliseconds < 1000, "a NonBacktracking pattern cannot take exponential time");
    }

    /// <summary>C31: values that try to escape the base path or the host are refused, or end up as ONE encoded segment under the base path on the same origin.</summary>
    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../admin")]
    [InlineData("a/b")]
    [InlineData("%2e%2e")]
    [InlineData("%2E%2E")]
    [InlineData("%252e%252e")]
    [InlineData("%2fadmin")]
    [InlineData("a%2Fb")]
    [InlineData("%5cadmin")]
    [InlineData("..%2f..")]
    [InlineData("?x=1")]
    [InlineData("#f")]
    [InlineData("\r\nHost: x")]
    [InlineData("//evil.example")]
    [InlineData("．．")]
    [InlineData("․․")]
    [InlineData("a\\b")]
    [InlineData("@evil.example")]
    [InlineData("x y")]
    public void PathTraversalAndHostEscape_AreRefusedOrContained(string value)
    {
        var built = DefinitionRequestBuilder.Build(Base, Operation(parameters: P("id")), Args("{\"id\":" + JsonSerializer.Serialize(value) + "}"));
        if (value.Contains('/') || value.Contains('\\') || value.Contains("%2f", StringComparison.OrdinalIgnoreCase) || value.Contains("%5c", StringComparison.OrdinalIgnoreCase) || value.Contains("2e", StringComparison.OrdinalIgnoreCase) && value.Contains('%'))
        {
            // S10: a slash, a backslash or a dot segment is refused outright after percent-decoding, never merely contained as an encoded segment.
            Assert.False(built.IsOk);
            Assert.Equal(DefinitionRunCodes.InvalidRequestTarget, built.ErrorCode);
            return;
        }

        if (!built.IsOk)
        {
            Assert.Equal(DefinitionRunCodes.InvalidRequestTarget, built.ErrorCode);
            return;
        }

        var uri = new Uri(built.Url!);
        Assert.Equal("api.example.test", uri.Host);
        Assert.Equal(443, uri.Port);
        Assert.StartsWith("/v1/users/", uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(3, uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(string.Empty, uri.Query);
        Assert.Equal(string.Empty, uri.Fragment);
        Assert.Null(DefinitionRequestBuilder.OriginCheck(Base, built.Url!));
    }

    /// <summary>C31: query names and values are encoded, only declared query parameters are sent, and the origin check rejects other hosts, ports, schemes and paths outside the base path.</summary>
    [Fact]
    public void QueryIsEncoded_AndOriginCheckRejectsOtherTargets()
    {
        var op = Operation("/search", P("q", "query"), P("page", "query", "integer", required: false));
        var built = DefinitionRequestBuilder.Build(Base + "/", op, Args("{\"q\":\"a&b=c d\",\"page\":2}"));
        Assert.Equal(Base + "/search?q=a%26b%3Dc%20d&page=2", built.Url);

        Assert.Null(DefinitionRequestBuilder.OriginCheck(Base, Base + "/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://evil.example/v1/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test:8443/v1/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "http://api.example.test/v1/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test/v2/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test/v1evil/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://user:pw@api.example.test/v1/x"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test/v1/x#f"));
        Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test/v1/../admin"));

        // S10: a paging link with an encoded dot segment or an encoded slash is refused (the origin check does not rely on the Uri class to normalise it).
        foreach (var link in new[] { "/v1/%2e%2e/admin", "/v1/%2E./admin", "/v1/.%2e/admin", "/v1/a%2f..%2fb", "/v1/a%5c..%5cb", "/v1/%252e%252e/admin", "/v1/./x" })
        {
            Assert.NotNull(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test" + link));
        }

        Assert.Null(DefinitionRequestBuilder.OriginCheck(Base, "https://api.example.test/v1/items?page=2&next=%2e%2e"));

        var next = DefinitionRequestBuilder.WithQuery(Base, built.Url!, "page", "3");
        Assert.Equal(Base + "/search?q=a%26b%3Dc%20d&page=3", next.Url);
    }

    /// <summary>S5 / C30: a model argument that is not declared, or that names a parameter the tool fixes, is refused (a fixed value is never overridden); a fixed value fills a required parameter and appears in the URL; fixed values obey the parameter rules and unknown fixed names are refused.</summary>
    [Fact]
    public void UndeclaredAndFixedParametersRefused()
    {
        var op = Operation("/orgs/{org}/users", P("org", pattern: "^[a-z]+$"), P("limit", "query", "integer", required: false), P("q", "query", required: false));
        const string fixedOrg = "{\"org\":\"acme\"}";

        var merged = DefinitionRequestBuilder.Build(Base, op, Args("{\"q\":\"x\"}"), fixedOrg);
        Assert.True(merged.IsOk, merged.ErrorMessage);
        Assert.Equal(Base + "/orgs/acme/users?q=x", merged.Url);

        var overridden = DefinitionRequestBuilder.Build(Base, op, Args("{\"org\":\"evil\",\"q\":\"x\"}"), fixedOrg);
        Assert.False(overridden.IsOk);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, overridden.ErrorCode);

        var undeclared = DefinitionRequestBuilder.Build(Base, op, Args("{\"secret\":\"x\"}"), fixedOrg);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, undeclared.ErrorCode);

        var unknownFixed = DefinitionRequestBuilder.Build(Base, op, Args("{}"), "{\"nope\":\"x\",\"org\":\"acme\"}");
        Assert.Equal(DefinitionRunCodes.DefinitionInvalid, unknownFixed.ErrorCode);
        Assert.Equal(DefinitionRunCodes.DefinitionInvalid, DefinitionRequestBuilder.Build(Base, op, Args("{}"), "[1]").ErrorCode);

        // A fixed value that breaks a rule (pattern, type, path safety) is refused at build time as well as at save time.
        Assert.Equal(DefinitionRunCodes.InvalidArguments, DefinitionRequestBuilder.Build(Base, op, Args("{}"), "{\"org\":\"ACME\"}").ErrorCode);
        Assert.Equal(DefinitionRunCodes.InvalidArguments, DefinitionRequestBuilder.Build(Base, op, Args("{}"), "{\"org\":5}").ErrorCode);
        Assert.Equal(DefinitionRunCodes.InvalidRequestTarget, DefinitionRequestBuilder.Build(Base, Operation("/orgs/{org}/users", P("org")), Args("{}"), "{\"org\":\"a/b\"}").ErrorCode);

        // Save-time validation: unknown names, wrong types, rule violations and oversize are refused; a valid object returns its names.
        Assert.Null(DefinitionRequestBuilder.ValidateFixedParameters(op, "{\"org\":\"acme\",\"limit\":5}", out var names));
        Assert.Equal(new[] { "limit", "org" }, names.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.NotNull(DefinitionRequestBuilder.ValidateFixedParameters(op, "{\"nope\":1}", out _));
        Assert.NotNull(DefinitionRequestBuilder.ValidateFixedParameters(op, "{\"org\":\"ACME\"}", out _));
        Assert.NotNull(DefinitionRequestBuilder.ValidateFixedParameters(op, "{\"limit\":\"five\"}", out _));
        Assert.NotNull(DefinitionRequestBuilder.ValidateFixedParameters(op, "{\"org\":null}", out _));
        Assert.NotNull(DefinitionRequestBuilder.ValidateFixedParameters(op, "[]", out _));
        Assert.NotNull(DefinitionRequestBuilder.ValidateFixedParameters(op, "{\"q\":\"" + new string('a', 9000) + "\"}", out _));

        // The derived schema leaves fixed names out of properties and required.
        var schema = JsonDocument.Parse(DefinitionToolSchemaDeriver.Derive(op, new HashSet<string>(StringComparer.Ordinal) { "org" })).RootElement;
        Assert.False(schema.GetProperty("properties").TryGetProperty("org", out _));
        Assert.True(schema.GetProperty("properties").TryGetProperty("q", out _));
        Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(), e => e.GetString() == "org");
    }

    private static List<JsonElement> Records(int count, Func<int, string>? make = null)    {
        make ??= i => "{\"id\":" + i + ",\"name\":\"row" + i + "\"}";
        return Enumerable.Range(0, count).Select(i => JsonDocument.Parse(make(i)).RootElement.Clone()).ToList();
    }

    /// <summary>C34: cap + 1 records mean truncated and exactly cap are kept; exactly cap means not truncated; the effective cap is the smallest of the hard cap, the revision, the tool and the operation.</summary>
    [Fact]
    public void Cap_And_Truncated_AreExact()
    {
        var over = ResultShaper.Shape(Records(1001), 1000);
        Assert.True(over.Truncated);
        Assert.Equal(1000, over.RowCount);

        var exact = ResultShaper.Shape(Records(1000), 1000);
        Assert.False(exact.Truncated);
        Assert.Equal(1000, exact.RowCount);

        Assert.Equal(1000, ResultLimits.EffectiveCap(1000, null, null));
        Assert.Equal(10, ResultLimits.EffectiveCap(10, null, null));
        Assert.Equal(5, ResultLimits.EffectiveCap(10, 5, null));
        Assert.Equal(3, ResultLimits.EffectiveCap(10, 5, 3));
        Assert.Equal(1000, ResultLimits.EffectiveCap(5000, 5000, 5000));

        var capped = ResultShaper.Shape(Records(11), ResultLimits.EffectiveCap(10, null, null));
        Assert.True(capped.Truncated);
        Assert.Equal(10, capped.RowCount);
        Assert.True(ResultShaper.Shape(Records(3), 3, moreAvailable: true).Truncated);
    }

    /// <summary>C34: the extractor never materialises more records than the room it is given, however large the page.</summary>
    [Fact]
    public void Extractor_StopsAtTheRoomGiven()
    {
        using var document = JsonDocument.Parse("{\"data\":{\"items\":[" + string.Join(',', Enumerable.Range(0, 5000).Select(i => "{\"i\":" + i + "}")) + "]}}");
        var sink = new List<JsonElement>();
        Assert.True(RecordExtractor.TryExtract(document.RootElement, "/data/items", 1001, sink, out var added));
        Assert.Equal(1001, sink.Count);
        Assert.Equal(1001, added);

        var single = new List<JsonElement>();
        Assert.True(RecordExtractor.TryExtract(JsonDocument.Parse("{\"id\":1}").RootElement, string.Empty, 5, single, out _));
        Assert.Single(single);
        Assert.False(RecordExtractor.TryExtract(document.RootElement, "/missing", 5, new List<JsonElement>(), out _));
    }

    /// <summary>C36: at most 50 records and 64 KiB is inline; above it the model gets columns, rowCount, truncated, a sample and the artifact reference, and nothing else of the records.</summary>
    [Fact]
    public void LargeResult_BecomesSummaryPlusArtifactDocument()
    {
        var small = ResultShaper.Shape(Records(50), 1000);
        Assert.True(small.IsInline);
        Assert.Equal(50, JsonDocument.Parse(small.ToToolJson(null, null)).RootElement.GetProperty("records").GetArrayLength());

        var shaped = ResultShaper.Shape(Records(800, i => "{\"id\":" + i + ",\"note\":\"" + (i == 799 ? "LAST-RECORD-MARKER" : "x") + "\"}"), 1000);
        Assert.False(shaped.IsInline);
        var artifactId = Guid.NewGuid();
        var json = shaped.ToToolJson(artifactId, null);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= ResultLimits.InlineBytes + 1024);
        var root = JsonDocument.Parse(json).RootElement;
        Assert.Equal(800, root.GetProperty("rowCount").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(50, root.GetProperty("sample").GetArrayLength());
        Assert.Equal(artifactId, root.GetProperty("artifactId").GetGuid());
        Assert.Equal(new[] { "columns", "rowCount", "truncated", "sample", "artifactId" }, root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.DoesNotContain("LAST-RECORD-MARKER", json, StringComparison.Ordinal);
        Assert.Equal(new[] { ("id", "number"), ("note", "string") }, root.GetProperty("columns").EnumerateArray().Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("type").GetString()!)).ToArray());

        using var document = JsonDocument.Parse(shaped.ArtifactDocument);
        Assert.Equal(800, document.RootElement.GetProperty("records").GetArrayLength());
        Assert.Contains("LAST-RECORD-MARKER", Encoding.UTF8.GetString(shaped.ArtifactDocument), StringComparison.Ordinal);

        var unavailable = JsonDocument.Parse(shaped.ToToolJson(null, "ARTIFACT_TENANT_QUOTA")).RootElement;
        Assert.Equal(JsonValueKind.Null, unavailable.GetProperty("artifactId").ValueKind);
        Assert.Equal("ARTIFACT_TENANT_QUOTA", unavailable.GetProperty("artifactUnavailable").GetString());
        Assert.DoesNotContain("LAST-RECORD-MARKER", shaped.ToToolJson(null, "ARTIFACT_TENANT_QUOTA"), StringComparison.Ordinal);
    }

    /// <summary>C36: three records of 60 KiB each (few records, many bytes) take the artifact path by size; a sample never exceeds 64 KiB.</summary>
    [Fact]
    public void FewLargeRecords_TakeTheArtifactPathByBytes()
    {
        var shaped = ResultShaper.Shape(Records(3, i => "{\"blob\":\"" + new string((char)('a' + i), 60 * 1024) + "\"}"), 1000);
        Assert.False(shaped.IsInline);
        var json = shaped.ToToolJson(Guid.NewGuid(), null);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= ResultLimits.InlineBytes + 1024);
        Assert.Equal(1, JsonDocument.Parse(json).RootElement.GetProperty("sample").GetArrayLength());
    }

    /// <summary>S14: 200 columns with 128-character names serialize to about 30 KiB; the summary keeps whole columns up to 8 KiB, the whole summary stays within its bound, and the artifact document still holds every column.</summary>
    [Fact]
    public void WideColumnList_IsCappedInTheSummary_ButNotInTheDocument()
    {
        var wide = ResultShaper.Shape(Records(60, i => "{" + string.Join(",", Enumerable.Range(0, 200).Select(c => "\"" + c.ToString("D3") + new string((char)('a' + c % 26), 125) + "\":" + i)) + "}"), 1000);
        var json = wide.ToToolJson(Guid.NewGuid(), null);
        var root = JsonDocument.Parse(json).RootElement;
        var columns = root.GetProperty("columns");
        var columnsBytes = Encoding.UTF8.GetByteCount(columns.GetRawText());
        Assert.InRange(columnsBytes, 1, ResultLimits.MaxSummaryColumnBytes);
        Assert.InRange(columns.GetArrayLength(), 1, 199);
        Assert.Equal("000", columns[0].GetProperty("name").GetString()![..3]); // whole columns from the front
        Assert.True(Encoding.UTF8.GetByteCount(json) <= ResultLimits.InlineBytes + ResultLimits.MaxSummaryColumnBytes + 1024);
        Assert.Equal(200, JsonDocument.Parse(wide.ArtifactDocument).RootElement.GetProperty("columns").GetArrayLength());
    }

    /// <summary>D7: at most 200 columns, names cut to 128 characters, mixed types named mixed, non-object records become one value column.</summary>
    [Fact]
    public void Columns_AreBounded_AndTyped()
    {
        var wide = ResultShaper.Shape(Records(60, i => "{" + string.Join(',', Enumerable.Range(0, 250).Select(c => "\"c" + c + "\":" + (c == 0 ? (i % 2 == 0 ? "1" : "\"s\"") : "1"))) + ",\"" + new string('n', 200) + "\":null}"), 1000);
        var columns = JsonDocument.Parse(wide.ToToolJson(Guid.NewGuid(), null)).RootElement.GetProperty("columns").EnumerateArray().ToList();
        Assert.Equal(200, columns.Count);
        Assert.Equal("mixed", columns[0].GetProperty("type").GetString());

        var names = ResultShaper.Shape(Records(60, _ => "{\"" + new string('n', 200) + "\":null}"), 1000);
        var column = JsonDocument.Parse(names.ToToolJson(Guid.NewGuid(), null)).RootElement.GetProperty("columns")[0];
        Assert.Equal(128, column.GetProperty("name").GetString()!.Length);
        Assert.Equal("null", column.GetProperty("type").GetString());

        var scalars = ResultShaper.Shape(Records(60, i => i.ToString()), 1000);
        Assert.Equal("value", JsonDocument.Parse(scalars.ToToolJson(Guid.NewGuid(), null)).RootElement.GetProperty("columns")[0].GetProperty("name").GetString());
    }
}
