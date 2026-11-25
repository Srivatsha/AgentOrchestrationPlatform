// File: SqlServerAdapterUnitTests.cs
// Unit tests of the pure parts of the SqlServer adapter, with no database (threat model R7, R8, R9, R10, R14, R31, R33, R34, R36): the connection builder (fixed keywords,
// validated IP with the certificate host name, read intent, no password in the string, shared-memory path only when asked), identifier quoting and LIKE escaping, the
// read-table SQL builder (only quoted declared identifiers and @ placeholders), the typed parameter factory (explicit types and sizes, ranges refused) and the error number table.

using System.Data;
using System.Net;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.Tests.Adapter;

/// <summary>Pure adapter tests.</summary>
public sealed class SqlServerAdapterUnitTests
{
    private static readonly ConnectionDetails Details = new("db.example.test", 1433, "LabErp", EncryptMode.Mandatory, false, true);

    // ------------------------------------------------------------------------------------------------------------ connection builder

    /// <summary>R31: the data source is tcp:validatedIp,port and the certificate host name is the configured name (so the pinned IP is still name-checked).</summary>
    [Fact]
    public void ConnectsByValidatedIpWithHostNameInCertificate()
    {
        var builder = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(Details, IPAddress.Parse("203.0.113.7"), false));

        Assert.Equal("tcp:203.0.113.7,1433", builder.DataSource);
        Assert.Equal("db.example.test", builder.HostNameInCertificate);
        Assert.Equal("LabErp", builder.InitialCatalog);
    }

    /// <summary>R33: every fixed safe keyword is set explicitly.</summary>
    [Fact]
    public void FixedKeywords()
    {
        var builder = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(Details, IPAddress.Parse("203.0.113.7"), false));

        Assert.False(builder.Pooling);
        Assert.False(builder.PersistSecurityInfo);
        Assert.False(builder.Enlist);
        Assert.False(builder.MultiSubnetFailover);
        Assert.Equal(string.Empty, builder.FailoverPartner);
        Assert.Equal(string.Empty, builder.AttachDBFilename);
        Assert.Equal(SqlConnectionColumnEncryptionSetting.Disabled, builder.ColumnEncryptionSetting);
        Assert.Equal("AgentPlatform.Relational", builder.ApplicationName);
        Assert.Equal(0, builder.ConnectRetryCount);
        Assert.Equal(RelationalLimits.ConnectTimeoutSeconds, builder.ConnectTimeout);
        Assert.Equal(SqlAuthenticationMethod.NotSpecified, builder.Authentication);
        Assert.False(builder.IntegratedSecurity);
        Assert.Equal(string.Empty, builder.Password);
        Assert.Equal(string.Empty, builder.UserID);
    }

    /// <summary>R14: read intent sets ApplicationIntent=ReadOnly; otherwise ReadWrite.</summary>
    [Fact]
    public void ReadIntentSetsApplicationIntent()
    {
        var readOnly = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(Details, IPAddress.Loopback, false));
        var readWrite = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(Details with { ReadIntent = false }, IPAddress.Loopback, false));

        Assert.Equal(ApplicationIntent.ReadOnly, readOnly.ApplicationIntent);
        Assert.Equal(ApplicationIntent.ReadWrite, readWrite.ApplicationIntent);
    }

    /// <summary>R34: the encrypt mode is taken from the details (Optional, Mandatory, Strict) and the trust flag from the details only.</summary>
    [Theory]
    [InlineData(EncryptMode.Optional, false)]
    [InlineData(EncryptMode.Mandatory, false)]
    [InlineData(EncryptMode.Strict, false)]
    [InlineData(EncryptMode.Mandatory, true)]
    public void EncryptModeAndTrustComeFromTheDetails(EncryptMode mode, bool trust)
    {
        var builder = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(Details with { Encrypt = mode, TrustServerCertificate = trust }, IPAddress.Loopback, false));

        Assert.Equal(mode switch { EncryptMode.Optional => "False", EncryptMode.Mandatory => "True", _ => "Strict" }, builder.Encrypt.ToString());
        Assert.Equal(trust, builder.TrustServerCertificate);
    }

    /// <summary>R36: a SQL password never enters the connection string; it is in a read-only SqlCredential; integrated security has no credential.</summary>
    [Fact]
    public void PasswordNeverInConnectionString()
    {
        const string marker = "MARKER-pw-9d31-xyz";
        using var login = DatabaseLogin.SqlPassword("marker_user_77", marker, "v1");

        var settings = SqlServerConnectionBuilder.Build(Details, IPAddress.Parse("203.0.113.7"), login);

        Assert.DoesNotContain(marker, settings.ConnectionString, StringComparison.Ordinal);
        Assert.DoesNotContain("marker_user_77", settings.ConnectionString, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", settings.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("User ID", settings.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(settings.Credential);
        Assert.Equal("marker_user_77", settings.Credential!.UserId);
        Assert.True(settings.Secret!.IsReadOnly());
        Assert.Equal(marker.Length, settings.Secret.Length);

        using var integrated = DatabaseLogin.IntegratedSecurity();
        var windows = SqlServerConnectionBuilder.Build(Details, IPAddress.Loopback, integrated);
        Assert.Null(windows.Credential);
        Assert.Null(windows.Secret);
        Assert.True(new SqlConnectionStringBuilder(windows.ConnectionString).IntegratedSecurity);
        settings.Secret.Dispose();
    }

    /// <summary>R31: a Development named instance on this machine uses shared memory (lpc:) only when the caller asks; otherwise it uses tcp:address\instance (SQL Browser).</summary>
    [Fact]
    public void NamedInstancePaths()
    {
        var instance = Details with { Server = @"localhost\SRI" };

        var local = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(instance, IPAddress.Loopback, false, sharedMemory: true));
        var remote = new SqlConnectionStringBuilder(SqlServerConnectionBuilder.BuildConnectionString(instance, IPAddress.Loopback, false));

        Assert.Equal(@"lpc:localhost\SRI", local.DataSource);
        Assert.Equal(@"tcp:127.0.0.1\SRI", remote.DataSource);
        Assert.Equal("localhost", local.HostNameInCertificate);
    }

    /// <summary>R33: server and database values that try to smuggle connection-string keywords are refused by the target policy, so the builder never sees them.</summary>
    [Theory]
    [InlineData("h;Database=master")]
    [InlineData("h;Failover Partner=x")]
    [InlineData("admin:h")]
    [InlineData(@"np:\\h\pipe\sql")]
    [InlineData(@"(localdb)\x")]
    [InlineData("h,1433;Authentication=ActiveDirectoryManagedIdentity")]
    [InlineData("tcp:h")]
    [InlineData("h h")]
    public void RefusesKeywordInjection(string server)
    {
        var policy = new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development");

        Assert.NotNull(policy.CheckDetails(Details with { Server = server }));
    }

    /// <summary>Settings cannot be built from a different keyword route: the builder exposes no caller-supplied keyword (only the typed fields).</summary>
    [Fact]
    public void TheBuilderTakesOnlyTypedFields()
    {
        var parameters = typeof(SqlServerConnectionBuilder).GetMethod(nameof(SqlServerConnectionBuilder.BuildConnectionString))!.GetParameters().Select(p => p.ParameterType).ToArray();

        Assert.Equal(new[] { typeof(ConnectionDetails), typeof(IPAddress), typeof(bool), typeof(bool) }, parameters);
    }

    // ------------------------------------------------------------------------------------------------------------ identifiers and LIKE

    /// <summary>R8: identifiers are quoted with ] doubled; empty, over 128 characters or control characters are refused.</summary>
    [Fact]
    public void IdentifierQuoting()
    {
        Assert.Equal("[abc]", ReadTableSqlBuilder.QuoteIdentifier("abc"));
        Assert.Equal("[a]]b]", ReadTableSqlBuilder.QuoteIdentifier("a]b"));
        Assert.Equal("[x]]; DROP TABLE t--]", ReadTableSqlBuilder.QuoteIdentifier("x]; DROP TABLE t--"));
        Assert.Equal("[" + new string('a', 128) + "]", ReadTableSqlBuilder.QuoteIdentifier(new string('a', 128)));
        Assert.Null(ReadTableSqlBuilder.QuoteIdentifier(new string('a', 129)));
        Assert.Null(ReadTableSqlBuilder.QuoteIdentifier(string.Empty));
        Assert.Null(ReadTableSqlBuilder.QuoteIdentifier(null));
        Assert.Null(ReadTableSqlBuilder.QuoteIdentifier("a\0b"));
        Assert.Null(ReadTableSqlBuilder.QuoteIdentifier("a\nb"));
    }

    /// <summary>R9: LIKE escaping covers the escape character, %, _ and [.</summary>
    [Theory]
    [InlineData("50%_[x", @"50\%\_\[x")]
    [InlineData(@"a\b", @"a\\b")]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    public void LikeEscaping(string raw, string expected) => Assert.Equal(expected, ReadTableSqlBuilder.EscapeLike(raw));

    // ------------------------------------------------------------------------------------------------------------ read-table builder

    private static readonly RelationalColumnDeclaration[] Columns =
    {
        new("Id", "int", false), new("Name", "nvarchar", false), new("Iban", "nvarchar", true), new("Amount", "decimal", false), new("a]b", "varchar", false),
    };

    private static ReadTableOperation Op(string[]? select = null, ReadTableFilter[]? filters = null, ReadTableOrder[]? order = null, int offset = 0, string[]? keys = null, string schema = "dbo", string name = "T") =>
        new(schema, name, Columns, select ?? new[] { "Id", "Name" }, filters ?? Array.Empty<ReadTableFilter>(), order ?? Array.Empty<ReadTableOrder>(), keys ?? new[] { "Id" }, offset);

    /// <summary>R9: the generated SQL holds only quoted declared identifiers and @ placeholders; no value appears in it; the operator text comes from the fixed enum.</summary>
    [Fact]
    public void GeneratedSqlHoldsOnlyPlaceholdersAndQuotedIdentifiers()
    {
        const string valueMarker = "VALUE-MARKER-1'; DROP";
        var built = ReadTableSqlBuilder.Build(
            Op(
                filters: new[]
                {
                    new ReadTableFilter("Name", FilterOperator.Eq, new object?[] { valueMarker }),
                    new ReadTableFilter("Id", FilterOperator.In, new object?[] { 1L, 2L, 3L }),
                    new ReadTableFilter("Name", FilterOperator.StartsWith, new object?[] { "50%_[x" }),
                    new ReadTableFilter("Amount", FilterOperator.Ge, new object?[] { 5m }),
                    new ReadTableFilter("Id", FilterOperator.IsNotNull, Array.Empty<object?>()),
                },
                order: new[] { new ReadTableOrder("Name", true) }, offset: 20), 11);

        Assert.NotNull(built.Statement);
        var sql = built.Statement!.Sql;
        Assert.DoesNotContain("VALUE-MARKER", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP", sql, StringComparison.Ordinal);
        Assert.Equal(
            "SELECT [Id], [Name] FROM [dbo].[T] AS [t] WHERE [Name] = @f0 AND [Id] IN (@f1_0, @f1_1, @f1_2) AND [Name] LIKE @f2 ESCAPE '\\' AND [Amount] >= @f3 AND [Id] IS NOT NULL "
            + "ORDER BY [t].[Name] DESC, [t].[Id] ASC OFFSET @o ROWS FETCH NEXT @n ROWS ONLY",
            sql);
        var names = built.Statement.Parameters.Select(p => p.ParameterName).ToArray();
        Assert.Equal(new[] { "@f0", "@f1_0", "@f1_1", "@f1_2", "@f2", "@f3", "@o", "@n" }, names);
        Assert.Equal(@"50\%\_\[x%", built.Statement.Parameters.Single(p => p.ParameterName == "@f2").Value);
        Assert.Equal(20, built.Statement.Parameters.Single(p => p.ParameterName == "@o").Value);
        Assert.Equal(11, built.Statement.Parameters.Single(p => p.ParameterName == "@n").Value);
        Assert.All(built.Statement.Parameters.Where(p => p.ParameterName.StartsWith("@f", StringComparison.Ordinal)), p => Assert.NotEqual(SqlDbType.Variant, p.SqlDbType));
    }

    /// <summary>R8: a column with ] in its declared name is quoted with the bracket doubled; a sensitive column is a constant.</summary>
    [Fact]
    public void BracketNamesAreDoubledAndSensitiveColumnsAreConstants()
    {
        var built = ReadTableSqlBuilder.Build(Op(select: new[] { "a]b", "Iban" }), 5);

        Assert.StartsWith("SELECT [a]]b], N'[redacted]' AS [Iban] FROM [dbo].[T] AS [t]", built.Statement!.Sql, StringComparison.Ordinal);
        Assert.Equal(new[] { "a]b", "Iban" }, built.Statement.ResultColumns.Select(c => c.Name).ToArray());
    }

    /// <summary>R9: refusals: undeclared columns anywhere, duplicates, empty selection, 101 in values, offset out of range, wrong value types, startsWith on a number.</summary>
    [Fact]
    public void RefusalsAreStable()
    {
        ReadTableFilter F(string c, FilterOperator o, params object?[] v) => new(c, o, v);

        Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, ReadTableSqlBuilder.Build(Op(select: new[] { "Nope" }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, ReadTableSqlBuilder.Build(Op(select: new[] { "Id", "Id" }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, ReadTableSqlBuilder.Build(Op(filters: new[] { F("Nope", FilterOperator.Eq, "x") }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, ReadTableSqlBuilder.Build(Op(order: new[] { new ReadTableOrder("Nope", false) }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, ReadTableSqlBuilder.Build(Op(keys: new[] { "Nope" }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(select: Array.Empty<string>()), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(filters: new[] { new ReadTableFilter("Id", FilterOperator.In, Enumerable.Range(0, 101).Select(i => (object?)(long)i).ToArray()) }), 5).ErrorCode);
        Assert.NotNull(ReadTableSqlBuilder.Build(Op(filters: new[] { new ReadTableFilter("Id", FilterOperator.In, Enumerable.Range(0, 100).Select(i => (object?)(long)i).ToArray()) }), 5).Statement);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(offset: 100_001), 5).ErrorCode);
        Assert.NotNull(ReadTableSqlBuilder.Build(Op(offset: 100_000), 5).Statement);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(filters: new[] { F("Id", FilterOperator.Eq, "text") }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(filters: new[] { F("Id", FilterOperator.StartsWith, "1") }), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(schema: "bad\0schema"), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(name: new string('x', 129)), 5).ErrorCode);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, ReadTableSqlBuilder.Build(Op(), 0).ErrorCode);
    }

    /// <summary>R9: there is no operator text anywhere in the request type: the filter operator is the enum, so a string cannot be passed as an operator.</summary>
    [Fact]
    public void OperatorsAreAClosedEnum()
    {
        Assert.Equal(
            new[] { "Eq", "Ne", "Lt", "Le", "Gt", "Ge", "In", "IsNull", "IsNotNull", "StartsWith" },
            Enum.GetNames<FilterOperator>());
        Assert.Equal(typeof(FilterOperator), typeof(ReadTableFilter).GetProperty(nameof(ReadTableFilter.Operator))!.PropertyType);
    }

    // ------------------------------------------------------------------------------------------------------------ typed parameters

    /// <summary>R7: every approved-query parameter has an explicit SqlDbType and, for strings, an explicit size; decimals carry precision and scale.</summary>
    [Fact]
    public void ExplicitTypesAndSizes()
    {
        var text = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.String, "abc", 40))!;
        var dec = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Decimal, 12.34m, null, 18, 2))!;
        var big = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Int64, 5L))!;
        var flag = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Boolean, true))!;
        var date = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Date, new DateOnly(2026, 1, 2)))!;
        var stamp = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.DateTime2, new DateTime(2026, 1, 2)))!;
        var offset = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.DateTimeOffset, DateTimeOffset.UnixEpoch))!;
        var guid = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Guid, Guid.Empty))!;
        var nothing = SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.String, null, 10))!;

        Assert.Equal(("@p", SqlDbType.NVarChar, 40), (text.ParameterName, text.SqlDbType, text.Size));
        Assert.Equal((SqlDbType.Decimal, (byte)18, (byte)2), (dec.SqlDbType, dec.Precision, dec.Scale));
        Assert.Equal(SqlDbType.BigInt, big.SqlDbType);
        Assert.Equal(SqlDbType.Bit, flag.SqlDbType);
        Assert.Equal(SqlDbType.Date, date.SqlDbType);
        Assert.IsType<DateTime>(date.Value);
        Assert.Equal(SqlDbType.DateTime2, stamp.SqlDbType);
        Assert.Equal(SqlDbType.DateTimeOffset, offset.SqlDbType);
        Assert.Equal(SqlDbType.UniqueIdentifier, guid.SqlDbType);
        Assert.Equal(DBNull.Value, nothing.Value);
        Assert.Equal(SqlDbType.NVarChar, nothing.SqlDbType);
    }

    /// <summary>R7: values outside their type are refused (null parameter, so the caller returns invalid_arguments before connecting).</summary>
    [Fact]
    public void RefusesOutOfRange()
    {
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.String, "abcd", 3)));
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Double, double.NaN)));
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Double, double.NegativeInfinity)));
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Decimal, 1.005m, null, 18, 2)));
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Decimal, 100m, null, 4, 2)));
        Assert.NotNull(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Decimal, 99.99m, null, 4, 2)));
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Int64, 5)));
        Assert.Null(SqlServerParameters.CreateApproved(new RelationalParameter("p", RelationalValueType.Boolean, "true")));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "tinyint", 256L));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "smallint", 40_000L));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "int", 3_000_000_000L));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "datetime", new DateTime(1700, 1, 1)));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "smalldatetime", new DateTime(2100, 1, 1)));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "smallmoney", 300_000m));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "real", double.MaxValue));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "nvarchar", new string('x', 4001)));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "xml", "<a/>"));
        Assert.Null(SqlServerParameters.CreateForColumn("@x", "int", null));
    }

    /// <summary>R7: a filter value for a varchar column binds as VarChar when it is ASCII and as NVarChar otherwise (a code-page conversion must not change what is matched).</summary>
    [Fact]
    public void VarcharColumnsBindUnicodeAsUnicode()
    {
        Assert.Equal(SqlDbType.VarChar, SqlServerParameters.CreateForColumn("@x", "varchar", "ascii")!.SqlDbType);
        Assert.Equal(SqlDbType.NVarChar, SqlServerParameters.CreateForColumn("@x", "varchar", "café")!.SqlDbType);
        Assert.Equal(SqlDbType.NVarChar, SqlServerParameters.CreateForColumn("@x", "nvarchar", "ascii")!.SqlDbType);
        Assert.Equal(SqlDbType.Int, SqlServerParameters.CreateForColumn("@x", "int", 5L)!.SqlDbType);
        Assert.Equal(SqlDbType.TinyInt, SqlServerParameters.CreateForColumn("@x", "tinyint", 5L)!.SqlDbType);
        Assert.Equal(SqlDbType.Money, SqlServerParameters.CreateForColumn("@x", "money", 5m)!.SqlDbType);
    }

    // ------------------------------------------------------------------------------------------------------------ error numbers and session text

    /// <summary>R10: the error-number table maps to the fixed codes.</summary>
    [Theory]
    [InlineData(18456, "DB_LOGIN_FAILED")]
    [InlineData(18452, "DB_LOGIN_FAILED")]
    [InlineData(4060, "DB_LOGIN_FAILED")]
    [InlineData(-1, "DB_UNREACHABLE")]
    [InlineData(2, "DB_UNREACHABLE")]
    [InlineData(40, "DB_UNREACHABLE")]
    [InlineData(53, "DB_UNREACHABLE")]
    [InlineData(10060, "DB_UNREACHABLE")]
    [InlineData(10061, "DB_UNREACHABLE")]
    [InlineData(11001, "DB_UNREACHABLE")]
    [InlineData(-2146893019, "DB_TLS_FAILED")]
    [InlineData(-2146893048, "DB_TLS_FAILED")]
    [InlineData(-2, "DB_TIMEOUT")]
    [InlineData(258, "DB_TIMEOUT")]
    [InlineData(1222, "DB_TIMEOUT")]
    [InlineData(229, "DB_PERMISSION_DENIED")]
    [InlineData(230, "DB_PERMISSION_DENIED")]
    [InlineData(262, "DB_PERMISSION_DENIED")]
    [InlineData(297, "DB_PERMISSION_DENIED")]
    [InlineData(207, "DB_OBJECT_NOT_FOUND")]
    [InlineData(208, "DB_OBJECT_NOT_FOUND")]
    [InlineData(245, "DB_CONVERSION_FAILED")]
    [InlineData(8114, "DB_CONVERSION_FAILED")]
    [InlineData(8115, "DB_CONVERSION_FAILED")]
    [InlineData(241, "DB_CONVERSION_FAILED")]
    [InlineData(1205, "DB_TRANSIENT")]
    [InlineData(40613, "DB_TRANSIENT")]
    [InlineData(102, "DB_QUERY_FAILED")]
    [InlineData(0, "DB_QUERY_FAILED")]
    [InlineData(547, "DB_QUERY_FAILED")]
    public void ErrorNumbersMapToFixedCodes(int number, string code) => Assert.Equal(code, SqlServerErrorMapper.MapNumber(number));

    /// <summary>R11: the session batch is the fixed text with only the integer lock timeout varying.</summary>
    [Fact]
    public void SessionBatchIsFixed()
    {
        Assert.Equal(
            "SET NOCOUNT ON; SET XACT_ABORT ON; SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON; SET IMPLICIT_TRANSACTIONS OFF; SET LOCK_TIMEOUT 2000; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SET QUERY_GOVERNOR_COST_LIMIT 100;",
            SqlServerCallSession.SessionSettingsBatch(2000, 100));
    }

    /// <summary>R12: the adapter holds no way to end a transaction except rolling back (source scan of the adapter folder for the end-of-transaction call names).</summary>
    [Fact]
    public void TheAdapterOnlyRollsBack()
    {
        var folder = Path.Combine(Root(), "src", "RelationalEngine", "AgentPlatform.RelationalEngine.SqlServer");
        var code = string.Join('\n', Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(File.ReadAllLines).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.Contains("RollbackAsync", code, StringComparison.Ordinal);
        Assert.DoesNotContain(".Commit", code, StringComparison.Ordinal);
        Assert.DoesNotContain("TransactionScope", code, StringComparison.Ordinal);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
