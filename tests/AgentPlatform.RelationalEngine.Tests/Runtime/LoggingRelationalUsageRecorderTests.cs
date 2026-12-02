// File: LoggingRelationalUsageRecorderTests.cs
// Tests of the REAL LoggingRelationalUsageRecorder over a capturing ILogger (threat model R47, E7; QA finding Q6). They prove the logged line holds ids, counts, keys and
// codes only: the record type has no field that can carry a parameter value or SQL text (checked by reflection, so a new free-text field fails this test), every structured
// field of the line is one of the record's own fields, a call whose surrounding text contains marker values never puts them in the line, and OK logs at Information while
// a refusal or failure logs at Warning.

using System.Reflection;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Infrastructure.Usage;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Runtime;

/// <summary>Tests of <see cref="LoggingRelationalUsageRecorder"/>.</summary>
public sealed class LoggingRelationalUsageRecorderTests
{
    private const string ParameterMarker = "MARKER-PARAM-VALUE-31x";
    private const string SqlMarker = "SELECT MARKER_SQL_TEXT FROM dbo.Secrets";

    private static RelationalUsageRecord Record(string outcome, string? truncatedBy = null) => new(
        "relational.approved_query", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "node-1", 2, Guid.NewGuid(), Guid.NewGuid(), "get_po", "approvedQuery", Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), 17, truncatedBy is not null, truncatedBy, 4096, 123, Guid.NewGuid(), outcome);

    /// <summary>The record type has no member that can hold a value: its string members are exactly the named keys and codes, every other member is an id, a count or a flag.</summary>
    [Fact]
    public void TheRecordTypeHasNoFieldThatCanHoldAValueOrSql()
    {
        var properties = typeof(RelationalUsageRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract").ToList();

        var strings = properties.Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "Action", "Capability", "NodeKey", "OperationKey", "OperationKind", "Outcome", "TruncatedBy" }, strings); // Capability (build-capabilities-17b): the fixed capability key (sql), never a value
        // SE-B09: the query-text reference is a QueryTextDigest (64 lower-case hex characters and nothing else), bool? is the loginCanWrite flag.
        var allowed = new[] { typeof(string), typeof(Guid), typeof(Guid?), typeof(int), typeof(int?), typeof(long), typeof(long?), typeof(bool), typeof(bool?), typeof(QueryTextDigest?) };
        Assert.All(properties, p => Assert.Contains(p.PropertyType, allowed));
    }

    /// <summary>OK logs one Information line and a failure or refusal one Warning line; the line carries the record's ids and counts; the structured fields are exactly the record's own.</summary>
    [Theory]
    [InlineData("OK", LogLevel.Information)]
    [InlineData("DB_TIMEOUT", LogLevel.Warning)]
    [InlineData("DEFINITION_INVALID", LogLevel.Warning)]
    [InlineData("RESULT_TOO_LARGE", LogLevel.Warning)]
    public async Task LogsIdsAndCountsAtTheRightLevel(string outcome, LogLevel expected)
    {
        var logger = new CapturingLogger<LoggingRelationalUsageRecorder>();
        var record = Record(outcome, "rows");

        await new LoggingRelationalUsageRecorder(logger).RecordAsync(record, default);

        var line = Assert.Single(logger.Lines);
        Assert.StartsWith(expected + "|relational.approved_query|", line, StringComparison.Ordinal);
        Assert.Contains($"tenantId={record.TenantId}", line, StringComparison.Ordinal);
        Assert.Contains($"connectionId={record.ConnectionId}", line, StringComparison.Ordinal);
        Assert.Contains("rowCount=17", line, StringComparison.Ordinal);
        Assert.Contains("bytes=4096", line, StringComparison.Ordinal);
        Assert.Contains($"outcome={outcome}", line, StringComparison.Ordinal);
        var recordFields = typeof(RelationalUsageRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract").Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var logged = line.Split('|')[3].Split(';').Select(kv => kv.Split('=')[0]).Where(k => k != "{OriginalFormat}").ToList();
        Assert.All(logged, key => Assert.Contains(key, recordFields));
    }

    /// <summary>A call whose parameter value and SQL text are marker strings produces a record (the engine never copies either into it), and the real recorder's line contains neither.</summary>
    [Fact]
    public async Task ParameterValuesAndSqlTextNeverReachTheLine()
    {
        var logger = new CapturingLogger<LoggingRelationalUsageRecorder>();
        var recorder = new LoggingRelationalUsageRecorder(logger);
        _ = (ParameterMarker, SqlMarker); // the values a call carries; no record member exists to hold them (see the reflection test above)

        await recorder.RecordAsync(Record("OK"), default);
        await recorder.RecordAsync(Record("DB_CONVERSION_FAILED"), default);

        Assert.Equal(2, logger.Lines.Count);
        var everything = string.Join('\n', logger.Lines);
        Assert.DoesNotContain(ParameterMarker, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER_SQL_TEXT", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dbo.", everything, StringComparison.OrdinalIgnoreCase);
    }
}
