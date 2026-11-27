// File: PartBSliceB2aTests.cs
// Unit tests of the relational pieces of project connections part b, slice B2a (no database):
//   * D2: objectKind on a readTable (parser allow-list, proposal builder, legacy default);
//   * SE-B15: a JSON string is accepted by the binder only for integer, number and boolean, by exact rules, for approved query parameters and for read-table filters, and the error names the
//     input and the type in words, never the value;
//   * SE-B10: OperationFingerprint.Compute (fixed content, display text excluded) and OperationVersionRules.Check (a key keeps its meaning across every published version; the readTable
//     column rule: removal, retyping and addition allowed, sensitive to not sensitive refused; additions reported).

using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Application;

/// <summary>Tests of the slice B2a Application-layer pieces.</summary>
public sealed class PartBSliceB2aTests
{
    private static readonly IReadOnlySet<string> SqlServer = new HashSet<string> { "SqlServer" };

    private const string Head = "{\"manifestVersion\":1,\"engine\":\"Relational\",\"provider\":\"SqlServer\",\"version\":\"1.0.0\",\"display\":{\"name\":\"x\",\"description\":\"y\",\"iconKey\":\"database\"},\"auth\":{\"type\":\"databaseLogin\"},\"operations\":[";

    /// <summary>Test helper: parse.</summary>
    private static RelationalManifestParseResult Parse(params string[] operations) => RelationalManifestParser.Parse(Head + string.Join(',', operations) + "]}", SqlServer);

    /// <summary>Test helper: spec.</summary>
    private static RelationalOperationSpec Spec(string operation)
    {
        var result = Parse(operation);
        Assert.True(result.IsValid, string.Join(";", result.Errors.Select(e => e.Code + "@" + e.Path)));
        return result.Manifest!.Operations[0];
    }

    /// <summary>Test helper: query.</summary>
    private static string Query(string key = "get_po", string sql = "SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po", string paramType = "string", string extraParam = "", string extraOp = "", string columns = "{\"name\":\"PoNumber\",\"type\":\"varchar\"}") =>
        "{\"key\":\"" + key + "\",\"displayName\":\"Get PO\",\"description\":\"d\",\"kind\":\"approvedQuery\",\"sql\":\"" + sql + "\",\"parameters\":[{\"name\":\"po\",\"type\":\"" + paramType + "\",\"required\":true" + extraParam + "}],\"columns\":[" + columns + "]" + extraOp + "}";

    /// <summary>Test helper: table.</summary>
    private static string Table(string key = "read_t", string name = "T", string columns = "{\"name\":\"Id\",\"type\":\"int\"},{\"name\":\"Amount\",\"type\":\"decimal\"},{\"name\":\"Active\",\"type\":\"bit\"},{\"name\":\"Name\",\"type\":\"varchar\"}", string extra = "", string objectKind = "") =>
        "{\"key\":\"" + key + "\",\"displayName\":\"Read T\",\"description\":\"d\",\"kind\":\"readTable\"" + objectKind + ",\"object\":{\"schema\":\"dbo\",\"name\":\"" + name + "\"},\"columns\":[" + columns + "],\"keyColumns\":[\"Id\"]" + extra + "}";

    // ------------------------------------------------------------------------------------------------------------------------------ D2

    /// <summary>D2: objectKind is accepted on a readTable for the four allow-listed values (and absent); an unknown value is refused without echoing it.</summary>
    [Theory]
    [InlineData("table", true)]
    [InlineData("view", true)]
    [InlineData("indexedView", true)]
    [InlineData("materializedView", true)]
    [InlineData("synonym", false)]
    [InlineData("TABLE", false)]
    [InlineData("", false)]
    public void ObjectKind_OnReadTable_AllowListed(string kind, bool accepted)
    {
        var result = Parse(Table(objectKind: ",\"objectKind\":\"" + kind + "\""));

        Assert.Equal(accepted, result.IsValid);
        if (!accepted)
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal("OBJECT_KIND_INVALID", error.Code);
            Assert.DoesNotContain("synonym", error.Message + error.Path, StringComparison.Ordinal);
        }
    }

    /// <summary>D2: a legacy readTable without objectKind still parses; objectKind on an approvedQuery or a describeSchema is refused (readTable only), and a non-string value is invalid.</summary>
    [Fact]
    public void ObjectKind_LegacyAbsent_Valid_ButRefusedOnOtherKinds()
    {
        Assert.True(Parse(Table()).IsValid);
        Assert.Contains(Parse(Query(extraOp: ",\"objectKind\":\"table\"")).Errors, e => e.Code == "OBJECT_KIND_NOT_ALLOWED");
        var describe = "{\"key\":\"d\",\"displayName\":\"D\",\"description\":\"d\",\"kind\":\"describeSchema\",\"objectKind\":\"view\",\"objects\":[{\"schema\":\"dbo\",\"name\":\"T\"}]}";
        Assert.Contains(Parse(describe).Errors, e => e.Code == "OBJECT_KIND_NOT_ALLOWED");
        Assert.Contains(Parse(Table(objectKind: ",\"objectKind\":5")).Errors, e => e.Code == "OBJECT_KIND_INVALID");
    }

    /// <summary>D2: the proposal builder writes objectKind per readTable (table, view, indexedView), a legacy IsView object without a kind reads as view, and the proposal parses.</summary>
    [Fact]
    public void ProposalBuilder_WritesObjectKind_AndTheProposalParses()
    {
        var columns = new[] { new IntrospectedColumn("Id", "int", false, true) };
        var introspection = new IntrospectionResult(new[]
        {
            new IntrospectedObject("dbo", "Orders", false, columns, IntrospectedObjectKinds.Table),
            new IntrospectedObject("dbo", "OrderView", true, columns, IntrospectedObjectKinds.View),
            new IntrospectedObject("dbo", "OrderTotals", true, columns, IntrospectedObjectKinds.IndexedView),
            new IntrospectedObject("dbo", "LegacyView", true, columns),
            new IntrospectedObject("dbo", "LegacyTable", false, columns),
        }, false, null, null);

        var proposal = IntrospectionProposalBuilder.Build(introspection, 2 * 1024 * 1024);

        using var document = JsonDocument.Parse(proposal.ManifestJson);
        var kinds = document.RootElement.GetProperty("operations").EnumerateArray().ToDictionary(o => o.GetProperty("object").GetProperty("name").GetString()!, o => o.GetProperty("objectKind").GetString());
        Assert.Equal("table", kinds["Orders"]);
        Assert.Equal("view", kinds["OrderView"]);
        Assert.Equal("indexedView", kinds["OrderTotals"]);
        Assert.Equal("view", kinds["LegacyView"]);
        Assert.Equal("table", kinds["LegacyTable"]);
        Assert.True(RelationalManifestParser.Parse(proposal.ManifestJson, SqlServer).IsValid);
    }

    // ---------------------------------------------------------------------------------------------------------------------------- SE-B15

    /// <summary>Test helper: bind query.</summary>
    private static BindResult BindQuery(string paramType, object value, string extraParam = "") =>
        RelationalArgumentBinder.Bind(Spec(Query(paramType: paramType, extraParam: extraParam)), JsonSerializer.Serialize(new Dictionary<string, object> { ["po"] = value }));

    /// <summary>SE-B15 corpus, integer: plain text digits are accepted and bound as a typed long; every other text is refused.</summary>
    [Theory]
    [InlineData("1042", true)]
    [InlineData("-7", true)]
    [InlineData("0", true)]
    [InlineData("999999999999999999", true)]
    [InlineData(" 1042", false)]
    [InlineData("1042 ", false)]
    [InlineData("1042\n", false)]
    [InlineData("1,042", false)]
    [InlineData("1e3", false)]
    [InlineData("+5", false)]
    [InlineData("0x10", false)]
    [InlineData("1.0", false)]
    [InlineData("", false)]
    [InlineData("-", false)]
    [InlineData("1000000000000000000", false)]
    [InlineData("١٠٤٢", false)]
    [InlineData("abc", false)]
    public void Integer_AcceptedAsExactText(string text, bool accepted)
    {
        var result = BindQuery("integer", text);

        Assert.Equal(accepted, result.IsOk);
        if (accepted)
        {
            Assert.Equal(long.Parse(text, System.Globalization.CultureInfo.InvariantCulture), Assert.Single(Assert.IsType<ApprovedQueryOperation>(result.Operation).Parameters).Value);
        }
    }

    /// <summary>SE-B15 corpus, number (no declared precision, bound as double): plain signed decimals are accepted, up to 38 characters; separators, exponent, plus, hex and non-ASCII digits are refused.</summary>
    [Theory]
    [InlineData("12.5", true)]
    [InlineData("-3", true)]
    [InlineData("0.0000000000000000000000000001", true)]
    [InlineData("12345678901234567890123456789", true)]
    [InlineData("1.5e3", false)]
    [InlineData("1e999", false)]
    [InlineData("+1.5", false)]
    [InlineData(".5", false)]
    [InlineData("5.", false)]
    [InlineData("1,5", false)]
    [InlineData("1 000", false)]
    [InlineData(" 1.5", false)]
    [InlineData("0x1F", false)]
    [InlineData("NaN", false)]
    [InlineData("Infinity", false)]
    [InlineData("123456789012345678901234567890", false)]
    [InlineData("1.12345678901234567890123456789", false)]
    [InlineData("١.٥", false)]
    public void Number_AcceptedAsExactText(string text, bool accepted) => Assert.Equal(accepted, BindQuery("number", text).IsOk);

    /// <summary>SE-B15, number with a declared precision and scale (bound as decimal): the text is checked exactly as a JSON number is, so precision and scale still bind.</summary>
    [Theory]
    [InlineData("123.45", true)]
    [InlineData("1234.5", false)]
    [InlineData("1.234", false)]
    public void Number_Decimal_PrecisionAndScaleStillApply(string text, bool accepted)
    {
        var result = BindQuery("number", text, ",\"precision\":5,\"scale\":2");

        Assert.Equal(accepted, result.IsOk);
        if (accepted)
        {
            Assert.Equal(123.45m, Assert.Single(Assert.IsType<ApprovedQueryOperation>(result.Operation).Parameters).Value);
        }
    }

    /// <summary>SE-B15 corpus, boolean: exactly true or false in any case; 1, 0, yes, padded text and JSON numbers are refused.</summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("FALSE", true)]
    [InlineData("True", true)]
    [InlineData("1", false)]
    [InlineData("0", false)]
    [InlineData("yes", false)]
    [InlineData("no", false)]
    [InlineData(" true", false)]
    [InlineData("true ", false)]
    [InlineData("", false)]
    public void Boolean_AcceptedAsExactText(string text, bool accepted)
    {
        var result = BindQuery("boolean", text);

        Assert.Equal(accepted, result.IsOk);
        if (accepted)
        {
            Assert.Equal(string.Equals(text, "true", StringComparison.OrdinalIgnoreCase), Assert.Single(Assert.IsType<ApprovedQueryOperation>(result.Operation).Parameters).Value);
        }
    }

    /// <summary>SE-B15: JSON numbers and booleans are still accepted as before, and a JSON string is still refused for date-less types it never applied to (a number for a boolean, a string for nothing else changes).</summary>
    [Fact]
    public void Existing_JsonTypes_Unchanged()
    {
        Assert.True(BindQuery("integer", 12).IsOk);
        Assert.True(BindQuery("boolean", true).IsOk);
        Assert.False(BindQuery("boolean", 1).IsOk);
        Assert.False(BindQuery("integer", 1.5).IsOk);
        Assert.False(BindQuery("string", 12).IsOk);
    }

    /// <summary>SE-B15: the failure is invalid_arguments (a refusal, never retried) with a sentence naming the input and the type in words and never the value.</summary>
    [Theory]
    [InlineData("integer", "a whole number")]
    [InlineData("number", "a number")]
    [InlineData("boolean", "true or false")]
    public void Failure_NamesInputAndType_NeverTheValue(string type, string words)
    {
        const string canary = "CANARY-VALUE-90210";

        var result = BindQuery(type, canary);

        Assert.Equal(RelationalErrorCodes.InvalidArguments, result.ErrorCode);
        Assert.Equal("Input po must be " + words + ".", result.Message);
        Assert.DoesNotContain(canary, result.Message, StringComparison.Ordinal);
        Assert.False(RelationalErrorCodes.IsTransient(result.ErrorCode!));
    }

    /// <summary>SE-B15: the read-table filter path reuses the same conversion: a typed filter value given as exact text is accepted for integer, decimal and bit columns (single value and in-list); padded or odd text is refused.</summary>
    [Fact]
    public void BindFilter_UsesTheSameTextRules()
    {
        var spec = Spec(Table());

        BindResult Filter(string column, string op, string valueJson) => RelationalArgumentBinder.Bind(spec, "{\"filters\":[{\"column\":\"" + column + "\",\"op\":\"" + op + "\"," + valueJson + "}]}");

        Assert.True(Filter("Id", "eq", "\"value\":\"42\"").IsOk);
        Assert.True(Filter("Id", "in", "\"values\":[\"1\",\"2\",3]").IsOk);
        Assert.True(Filter("Amount", "ge", "\"value\":\"12.50\"").IsOk);
        Assert.True(Filter("Active", "eq", "\"value\":\"true\"").IsOk);
        Assert.False(Filter("Id", "eq", "\"value\":\" 42\"").IsOk);
        Assert.False(Filter("Id", "eq", "\"value\":\"1e3\"").IsOk);
        Assert.False(Filter("Id", "in", "\"values\":[\"1\",\"+2\"]").IsOk);
        Assert.False(Filter("Amount", "ge", "\"value\":\"1,5\"").IsOk);
        Assert.False(Filter("Active", "eq", "\"value\":\"1\"").IsOk);
        Assert.False(Filter("Id", "eq", "\"value\":\"١٢\"").IsOk);
        var filter = Assert.Single(Assert.IsType<ReadTableOperation>(Filter("Id", "eq", "\"value\":\"42\"").Operation).Filters);
        Assert.Equal(42L, Assert.Single(filter.Values));
    }

    // ---------------------------------------------------------------------------------------------------------------------------- SE-B10

    /// <summary>SE-B10: the fingerprint is 64 lower-case hex characters, stable for the same content, and ignores display name, description and objectKind.</summary>
    [Fact]
    public void Fingerprint_SameContent_SameHash_DisplayTextIgnored()
    {
        var a = Spec(Query());
        var renamed = Spec(Query().Replace("Get PO", "Another name", StringComparison.Ordinal).Replace("\"description\":\"d\"", "\"description\":\"other words\"", StringComparison.Ordinal));
        var t1 = Spec(Table());
        var t2 = Spec(Table(objectKind: ",\"objectKind\":\"view\""));

        var hash = OperationFingerprint.Compute(a);

        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, OperationFingerprint.Compute(Spec(Query())));
        Assert.Equal(hash, OperationFingerprint.Compute(renamed));
        Assert.Equal(OperationFingerprint.Compute(t1), OperationFingerprint.Compute(t2));
    }

    /// <summary>SE-B10: every content field changes the fingerprint (sql, a parameter's type, required flag, sensitivity, a column, limit, timeout; for a readTable the object, key columns, limit and timeout) but a readTable's columns do not.</summary>
    [Fact]
    public void Fingerprint_ChangesWithEveryContentField()
    {
        var baseHash = OperationFingerprint.Compute(Spec(Query()));
        var changed = new[]
        {
            Query(sql: "SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber <> @po"),
            Query(paramType: "integer"),
            Query(extraParam: ",\"sensitive\":true"),
            Query(extraParam: ",\"maxLength\":10"),
            Query(columns: "{\"name\":\"PoNumber\",\"type\":\"nvarchar\"}"),
            Query(columns: "{\"name\":\"PoNumber\",\"type\":\"varchar\",\"sensitive\":true}"),
            Query(extraOp: ",\"limit\":50"),
            Query(extraOp: ",\"timeoutSeconds\":5"),
        };

        Assert.All(changed, c => Assert.NotEqual(baseHash, OperationFingerprint.Compute(Spec(c))));
        Assert.Equal(changed.Length, changed.Select(c => OperationFingerprint.Compute(Spec(c))).Distinct().Count());

        var tableHash = OperationFingerprint.Compute(Spec(Table()));
        Assert.NotEqual(tableHash, OperationFingerprint.Compute(Spec(Table(name: "U"))));
        Assert.NotEqual(tableHash, OperationFingerprint.Compute(Spec(Table(extra: ",\"limit\":10"))));
        Assert.NotEqual(tableHash, OperationFingerprint.Compute(Spec(Table(extra: ",\"timeoutSeconds\":4"))));
        Assert.Equal(tableHash, OperationFingerprint.Compute(Spec(Table(columns: "{\"name\":\"Id\",\"type\":\"int\"},{\"name\":\"Extra\",\"type\":\"int\"}"))));
    }

    /// <summary>Test helper: ops.</summary>
    private static IReadOnlyList<RelationalOperationSpec> Ops(params string[] operations) => Parse(operations).Manifest!.Operations;

    /// <summary>SE-B10: the same content under the same key is allowed; a new key is free; a candidate that only adds an operation is allowed.</summary>
    [Fact]
    public void VersionRules_SameContent_Allowed()
    {
        var v1 = Ops(Query(), Table());

        var check = OperationVersionRules.Check(new[] { v1 }, Ops(Query(), Table(), Query(key: "other", sql: "SELECT PoNumber FROM dbo.Other WHERE PoNumber = @po")));

        Assert.True(check.IsAllowed);
        Assert.Empty(check.ColumnAdditions);
    }

    /// <summary>SE-B10: changed SQL, changed limit and changed timeout under the same key are OPERATION_KEY_REUSED.</summary>
    [Theory]
    [InlineData("SELECT PoNumber FROM dbo.Secrets WHERE PoNumber = @po", "")]
    [InlineData("SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po", ",\"limit\":5")]
    [InlineData("SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po", ",\"timeoutSeconds\":3")]
    public void VersionRules_ChangedContent_Refused(string sql, string extraOp)
    {
        var published = new[] { Ops(Query()) };

        var check = OperationVersionRules.Check(published, Ops(Query(sql: sql, extraOp: extraOp)));

        var violation = Assert.Single(check.Violations);
        Assert.Equal(("get_po", "OPERATION_KEY_REUSED", OperationVersionRules.ContentChanged), (violation.Key, violation.Code, violation.Reason));
    }

    /// <summary>SE-B10: a readTable's limit, timeout and object changes are refused like any content change.</summary>
    [Theory]
    [InlineData(",\"limit\":10", "T")]
    [InlineData(",\"timeoutSeconds\":4", "T")]
    [InlineData("", "Other")]
    public void VersionRules_ReadTable_ChangedContent_Refused(string extra, string name)
    {
        var check = OperationVersionRules.Check(new[] { Ops(Table()) }, Ops(Table(name: name, extra: extra)));

        Assert.Equal(OperationVersionRules.ContentChanged, Assert.Single(check.Violations).Reason);
    }

    /// <summary>SE-B10: a key removed in v2 and re-added in v3 with other content is refused; re-added with the same content it is allowed.</summary>
    [Fact]
    public void VersionRules_RemovedThenReAdded_DifferentContent_Refused()
    {
        var v1 = Ops(Query(), Table());
        var v2 = Ops(Table());
        var published = new[] { v1, v2 };

        var different = OperationVersionRules.Check(published, Ops(Table(), Query(sql: "SELECT PoNumber FROM dbo.Secrets WHERE PoNumber = @po")));
        var same = OperationVersionRules.Check(published, Ops(Table(), Query()));

        Assert.Equal("get_po", Assert.Single(different.Violations).Key);
        Assert.True(same.IsAllowed);
    }

    /// <summary>SE-B10 column rule: a sensitive column may not become not sensitive (also after being removed and re-added); removal, retyping and addition of columns are allowed and the additions are reported per key.</summary>
    [Fact]
    public void VersionRules_ColumnRule_SensitiveCannotBecomePlain_AdditionsReported()
    {
        var sensitive = Table(columns: "{\"name\":\"Id\",\"type\":\"int\"},{\"name\":\"Ssn\",\"type\":\"varchar\",\"sensitive\":true},{\"name\":\"Name\",\"type\":\"varchar\"}");
        var published = new[] { Ops(sensitive) };

        var unmasked = OperationVersionRules.Check(published, Ops(Table(columns: "{\"name\":\"Id\",\"type\":\"int\"},{\"name\":\"Ssn\",\"type\":\"varchar\"},{\"name\":\"Name\",\"type\":\"varchar\"}")));
        var removedThenPlain = OperationVersionRules.Check(new[] { published[0], Ops(Table(columns: "{\"name\":\"Id\",\"type\":\"int\"}")) }, Ops(Table(columns: "{\"name\":\"Id\",\"type\":\"int\"},{\"name\":\"Ssn\",\"type\":\"varchar\"}")));
        var allowed = OperationVersionRules.Check(published, Ops(Table(columns: "{\"name\":\"Id\",\"type\":\"bigint\"},{\"name\":\"Ssn\",\"type\":\"varchar\",\"sensitive\":true},{\"name\":\"Phone\",\"type\":\"varchar\"},{\"name\":\"Email\",\"type\":\"varchar\"}")));
        var removed = OperationVersionRules.Check(published, Ops(Table(columns: "{\"name\":\"Id\",\"type\":\"int\"}")));

        Assert.Equal(OperationVersionRules.ColumnSensitivityLowered, Assert.Single(unmasked.Violations).Reason);
        Assert.Equal(OperationVersionRules.ColumnSensitivityLowered, Assert.Single(removedThenPlain.Violations).Reason);
        Assert.True(allowed.IsAllowed);
        var addition = Assert.Single(allowed.ColumnAdditions);
        Assert.Equal("read_t", addition.Key);
        Assert.Equal(new[] { "Phone", "Email" }, addition.Columns);
        Assert.True(removed.IsAllowed);
        Assert.Empty(removed.ColumnAdditions);
    }
}
