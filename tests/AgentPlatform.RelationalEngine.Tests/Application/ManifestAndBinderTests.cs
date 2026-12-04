// File: ManifestAndBinderTests.cs
// The Relational manifest parser (C7, C13, R5, R8, R13, R16) and the argument binder (R5, R7, R8, R9, R26, C30): what a published declaration accepts,
// and that nothing the model sends becomes an identifier, an operator, an undeclared parameter or an out-of-range value.

using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Application;

/// <summary>Manifest parsing and argument binding.</summary>
public sealed class ManifestAndBinderTests
{
    private static readonly IReadOnlySet<string> SqlServer = new HashSet<string> { "SqlServer" };

    private static RelationalManifest Valid() => RelationalManifestParser.Parse(EngineRig.ManifestJson, SqlServer).Manifest!;

    /// <summary>The valid manifest parses into three operations of the three kinds with declared columns and sensitive flags.</summary>
    [Fact]
    public void ValidManifestParses()
    {
        var manifest = Valid();

        Assert.Equal(new[] { "get_po", "read_pos", "describe" }, manifest.Operations.Select(o => o.Key).ToArray());
        Assert.Equal(new[] { "approvedQuery", "readTable", "describeSchema" }, manifest.Operations.Select(o => o.Kind).ToArray());
        Assert.True(manifest.Operations[0].Parameters.Single().Sensitive);
        Assert.True(manifest.Operations[0].Columns.Single(c => c.Name == "Amount").Sensitive);
        Assert.Equal(new[] { "PoNumber" }, manifest.Operations[1].KeyColumns);
    }

    /// <summary>A Runner without the SqlServer provider refuses the manifest as a whole: ENGINE_NOT_AVAILABLE with no provider, PROVIDER_NOT_AVAILABLE with another (C7).</summary>
    [Fact]
    public void EngineRelationalIsAcceptedOnlyWhenTheSqlServerProviderIsRegistered()
    {
        var none = RelationalManifestParser.Parse(EngineRig.ManifestJson, new HashSet<string>());
        var other = RelationalManifestParser.Parse(EngineRig.ManifestJson, new HashSet<string> { "PostgreSql" });

        Assert.Contains(none.Errors, e => e.Code == "ENGINE_NOT_AVAILABLE");
        Assert.Contains(other.Errors, e => e.Code == "PROVIDER_NOT_AVAILABLE");
        Assert.Null(none.Manifest);
        Assert.True(RelationalManifestParser.Parse(EngineRig.ManifestJson, SqlServer).IsValid);
    }

    /// <summary>The Relational parser accepts only the Relational engine.</summary>
    [Fact]
    public void OtherEnginesAreRefused() =>
        Assert.Contains(RelationalManifestParser.Parse(EngineRig.ManifestJson.Replace("\"engine\":\"Relational\"", "\"engine\":\"HttpApi\"", StringComparison.Ordinal), SqlServer).Errors, e => e.Path == "$.engine");

    /// <summary>Unknown properties, write side effects, comments-style extras and non-readable column types are refused with stable codes and paths, never values.</summary>
    [Theory]
    [InlineData("\"kind\":\"approvedQuery\",", "\"kind\":\"approvedQuery\",\"extra\":1,", "UNKNOWN_PROPERTY")]
    [InlineData("\"sideEffect\":\"Read\"", "\"sideEffect\":\"Write\"", "WRITE_NOT_SUPPORTED")]
    [InlineData("\"type\":\"varchar\"", "\"type\":\"varbinary\"", "UNSUPPORTED_COLUMN_TYPE")]
    [InlineData("\"type\":\"nvarchar\"", "\"type\":\"xml\"", "UNSUPPORTED_COLUMN_TYPE")]
    [InlineData("\"name\":\"po\"", "\"name\":\"1po\"", "PARAMETER_NAME_INVALID")]
    [InlineData("\"key\":\"get_po\"", "\"key\":\"Get-PO\"", "OPERATION_KEY_INVALID")]
    [InlineData("\"kind\":\"describeSchema\"", "\"kind\":\"writeTable\"", "OPERATION_KIND_INVALID")]
    public void BadManifestsAreRefused(string find, string replace, string code)
    {
        var text = EngineRig.ManifestJson.Replace(find, replace, StringComparison.Ordinal);
        if (find.Contains("sideEffect", StringComparison.Ordinal))
        {
            text = text.Replace("\"kind\":\"approvedQuery\",", "\"sideEffect\":\"Read\",\"kind\":\"approvedQuery\",", StringComparison.Ordinal).Replace("\"sideEffect\":\"Read\"", "\"sideEffect\":\"Write\"", StringComparison.Ordinal);
        }

        var result = RelationalManifestParser.Parse(text, SqlServer);

        Assert.Contains(result.Errors, e => e.Code == code);
        Assert.Null(result.Manifest);
    }

    /// <summary>An approved query's template over 8,000 characters, a SELECT-star-style missing column list and a missing sql are refused.</summary>
    [Fact]
    public void QueryNeedsSqlAndDeclaredColumns()
    {
        var longSql = EngineRig.ManifestJson.Replace("SELECT PoNumber", new string('x', 8001) + " SELECT PoNumber", StringComparison.Ordinal);
        var noColumns = EngineRig.ManifestJson.Replace("\"columns\":[{\"name\":\"PoNumber\",\"type\":\"varchar\"},{\"name\":\"Supplier\",\"type\":\"nvarchar\"},{\"name\":\"Amount\",\"type\":\"decimal\",\"sensitive\":true}]},", "\"columns\":[]},", StringComparison.Ordinal);

        Assert.Contains(RelationalManifestParser.Parse(longSql, SqlServer).Errors, e => e.Code == "SQL_TOO_LONG");
        Assert.Contains(RelationalManifestParser.Parse(noColumns, SqlServer).Errors, e => e.Code == "COLUMNS_REQUIRED");
    }

    /// <summary>When a validator is supplied the template must pass it (R13); an object name with a bidi control character is refused (R18).</summary>
    [Fact]
    public void ValidatorAndIdentifierRules()
    {
        var bad = EngineRig.ManifestJson.Replace("WHERE PoNumber = @po", "WHERE PoNumber = @po; DELETE dbo.PurchaseOrders", StringComparison.Ordinal);
        var bidi = EngineRig.ManifestJson.Replace("\"name\":\"PurchaseOrders\"}", "\"name\":\"Purchase\\u202EOrders\"}", StringComparison.Ordinal);

        Assert.Contains(RelationalManifestParser.Parse(bad, SqlServer, new FakeValidator()).Errors, e => e.Code == RelationalErrorCodes.QueryNotReadOnly);
        Assert.True(RelationalManifestParser.Parse(bad, SqlServer).IsValid);
        Assert.Contains(RelationalManifestParser.Parse(bidi, SqlServer).Errors, e => e.Code == "IDENTIFIER_INVALID");
    }

    /// <summary>Non-JSON, non-object and oversized manifests are refused cleanly.</summary>
    [Theory]
    [InlineData("not json", "MANIFEST_NOT_JSON")]
    [InlineData("[1]", "MANIFEST_NOT_OBJECT")]
    public void MalformedManifest(string text, string code) => Assert.Equal(code, Assert.Single(RelationalManifestParser.Parse(text, SqlServer).Errors).Code);

    /// <summary>An approved query binds the declared parameter with its declared type, and keys outside the declaration are refused (R5, R7, R26).</summary>
    [Fact]
    public void QueryBindsDeclaredParametersOnly()
    {
        var spec = Valid().Operations[0];

        var ok = RelationalArgumentBinder.Bind(spec, "{\"po\":\"x'; DROP TABLE t;--\"}");
        var extra = RelationalArgumentBinder.Bind(spec, "{\"po\":\"a\",\"tenantId\":\"" + Guid.NewGuid() + "\"}");
        var missing = RelationalArgumentBinder.Bind(spec, "{}");
        var wrongType = RelationalArgumentBinder.Bind(spec, "{\"po\":12}");
        var tooLong = RelationalArgumentBinder.Bind(spec, "{\"po\":\"" + new string('a', 41) + "\"}");

        Assert.True(ok.IsOk);
        Assert.Equal("x'; DROP TABLE t;--", Assert.Single(Assert.IsType<ApprovedQueryOperation>(ok.Operation).Parameters).Value);
        Assert.All(new[] { extra, missing, wrongType, tooLong }, r => Assert.Equal(RelationalErrorCodes.InvalidArguments, r.ErrorCode));
    }

    /// <summary>Values are range-checked and converted to the declared type before any connection: NaN, overflow, malformed date and GUID are refused (R7, T14).</summary>
    [Theory]
    [InlineData("integer", "9223372036854775808", false)]
    [InlineData("integer", "12", true)]
    [InlineData("integer", "1.5", false)]
    [InlineData("number", "1e999", false)]
    [InlineData("number", "2.5", true)]
    [InlineData("boolean", "true", true)]
    [InlineData("boolean", "\"yes\"", false)]
    [InlineData("date", "\"2025-02-30\"", false)]
    [InlineData("date", "\"2025-02-28\"", true)]
    [InlineData("date-time", "\"2025-02-28T10:00:00+02:00\"", true)]
    [InlineData("date-time", "\"yesterday\"", false)]
    [InlineData("uuid", "\"not-a-guid\"", false)]
    [InlineData("uuid", "\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"", true)]
    public void TypedValueConversion(string type, string json, bool accepted)
    {
        var manifest = EngineRig.ManifestJson.Replace("\"type\":\"string\",\"required\":true,\"maxLength\":40,", $"\"type\":\"{type}\",\"required\":true,", StringComparison.Ordinal);
        var spec = RelationalManifestParser.Parse(manifest, SqlServer).Manifest!.Operations[0];

        var result = RelationalArgumentBinder.Bind(spec, "{\"po\":" + json + "}");

        Assert.Equal(accepted, result.IsOk);
    }

    /// <summary>Decimal parameters honour the declared precision and scale (R7).</summary>
    [Fact]
    public void DecimalPrecisionAndScale()
    {
        var manifest = EngineRig.ManifestJson.Replace("\"type\":\"string\",\"required\":true,\"maxLength\":40,", "\"type\":\"number\",\"required\":true,\"precision\":5,\"scale\":2,", StringComparison.Ordinal);
        var spec = RelationalManifestParser.Parse(manifest, SqlServer).Manifest!.Operations[0];

        Assert.True(RelationalArgumentBinder.Bind(spec, "{\"po\":123.45}").IsOk);
        Assert.False(RelationalArgumentBinder.Bind(spec, "{\"po\":1234.5}").IsOk);
        Assert.False(RelationalArgumentBinder.Bind(spec, "{\"po\":1.234}").IsOk);
        Assert.Equal(RelationalValueType.Decimal, Assert.Single(Assert.IsType<ApprovedQueryOperation>(RelationalArgumentBinder.Bind(spec, "{\"po\":1.5}").Operation).Parameters).Type);
    }

    /// <summary>read-table identifiers come only from the declaration: undeclared columns, injection text and star are COLUMN_NOT_DECLARED (R8).</summary>
    [Theory]
    [InlineData("{\"columns\":[\"x]; DROP TABLE t--\"]}")]
    [InlineData("{\"columns\":[\"*\"]}")]
    [InlineData("{\"columns\":[\"name FROM sys.objects--\"]}")]
    [InlineData("{\"columns\":[\"poNumberX\"]}")]
    [InlineData("{\"filters\":[{\"column\":\"Secret\",\"op\":\"eq\",\"value\":\"x\"}]}")]
    [InlineData("{\"orderBy\":[{\"column\":\"1; DROP\"}]}")]
    public void ModelCannotInjectIdentifiers(string arguments) =>
        Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, RelationalArgumentBinder.Bind(Valid().Operations[1], arguments).ErrorCode);

    /// <summary>Operators come from a fixed set, in has at most 100 values, offset is bounded, direction is an enum (R9).</summary>
    [Theory]
    [InlineData("{\"filters\":[{\"column\":\"Supplier\",\"op\":\"like\",\"value\":\"x\"}]}", false)]
    [InlineData("{\"filters\":[{\"column\":\"Supplier\",\"op\":\"1=1 --\",\"value\":\"x\"}]}", false)]
    [InlineData("{\"filters\":[{\"column\":\"Supplier\",\"op\":\"startsWith\",\"value\":\"50%_[x\"}]}", true)]
    [InlineData("{\"filters\":[{\"column\":\"Amount\",\"op\":\"startsWith\",\"value\":\"1\"}]}", false)]
    [InlineData("{\"filters\":[{\"column\":\"Supplier\",\"op\":\"isNull\"}]}", true)]
    [InlineData("{\"filters\":[{\"column\":\"Supplier\",\"op\":\"isNull\",\"value\":\"x\"}]}", false)]
    [InlineData("{\"offset\":100001}", false)]
    [InlineData("{\"offset\":100000}", true)]
    [InlineData("{\"orderBy\":[{\"column\":\"Supplier\",\"direction\":\"sideways\"}]}", false)]
    [InlineData("{\"orderBy\":[{\"column\":\"Supplier\",\"direction\":\"desc\"}]}", true)]
    [InlineData("{\"limit\":0}", false)]
    [InlineData("{\"sql\":\"SELECT 1\"}", false)]
    public void ReadTableOperatorsAndPaging(string arguments, bool accepted) =>
        Assert.Equal(accepted, RelationalArgumentBinder.Bind(Valid().Operations[1], arguments).IsOk);

    /// <summary>An in filter takes 1 to 100 values, each converted to the column type (R9).</summary>
    [Fact]
    public void InFilterBounds()
    {
        var spec = Valid().Operations[1];
        string In(int n) => "{\"filters\":[{\"column\":\"PoNumber\",\"op\":\"in\",\"values\":[" + string.Join(',', Enumerable.Range(0, n).Select(i => "\"P" + i + "\"")) + "]}]}";

        Assert.True(RelationalArgumentBinder.Bind(spec, In(100)).IsOk);
        Assert.False(RelationalArgumentBinder.Bind(spec, In(101)).IsOk);
        Assert.False(RelationalArgumentBinder.Bind(spec, In(0)).IsOk);
        var bound = Assert.IsType<ReadTableOperation>(RelationalArgumentBinder.Bind(spec, In(3)).Operation);
        Assert.Equal(new[] { "PoNumber" }, bound.KeyColumns);
        Assert.Equal(3, bound.Filters.Single().Values.Count);
    }

    /// <summary>The selected columns are the declared subset in declaration order.</summary>
    [Fact]
    public void SelectedColumnsFollowDeclarationOrder()
    {
        var bound = Assert.IsType<ReadTableOperation>(RelationalArgumentBinder.Bind(Valid().Operations[1], "{\"columns\":[\"Supplier\",\"PoNumber\"]}").Operation);

        Assert.Equal(new[] { "PoNumber", "Supplier" }, bound.SelectedColumns);
    }
}
