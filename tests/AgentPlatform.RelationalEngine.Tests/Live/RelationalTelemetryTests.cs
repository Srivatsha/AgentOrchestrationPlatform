// File: RelationalTelemetryTests.cs
// LIVE test of threat model R46 (QA finding Q4): the Activities started while the REAL SqlServerRelationalProvider runs an approved query against a real SQL Server
// carry no SQL text, no parameter value, no database error text, no login name or password, no connection string. This test project may not reference OpenTelemetry.*
// (architecture test: only the observability library and the hosts do), so it captures with System.Diagnostics.ActivityListener, which sees the same Activities the
// OpenTelemetry pipeline would export, BEFORE any processor runs; passing here is therefore stricter than the exported spans. Every tag, tag object, event, event tag,
// baggage item, status description and display name of every captured Activity is searched for the markers. The engine starts no Activity of its own today (it logs
// and records usage instead), and SqlClient 5.2 emits diagnostic-listener events, not Activities, so the captured set may be empty; the test then still proves the
// negative for whatever a future instrumentation adds, and it fails if any such Activity ever carries a forbidden key or marker.

using System.Diagnostics;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Telemetry content of the engine's database calls.</summary>
[Collection(ScratchCollection.Name)]
public sealed class RelationalTelemetryTests
{
    private const string Marker = "MARKER-TELEMETRY-VALUE-58q";
    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public RelationalTelemetryTests(ScratchFixture fixture) => _fixture = fixture;

    private static readonly string[] ForbiddenKeys =
    {
        "db.statement", "db.query.text", "db.query.parameter", "db.user", "db.connection_string", "enduser.id", "user", "login", "password", "pwd", "exception.message", "exception.stacktrace",
    };

    /// <summary>R46: a successful call and a forced conversion error leave no SQL text, marker value, error text, login or password in any Activity.</summary>
    [LiveFact]
    public async Task SpansHoldNoSqlOrValues()
    {
        const string okSql = "SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po";
        const string failSql = "SELECT CAST(CAST(@po AS int) AS varchar(20)) AS PoNumber, N'x' AS Supplier, CAST(1 AS decimal(18,2)) AS Amount";
        var columns = new[] { new RelationalColumnDeclaration("PoNumber", "varchar", false), new RelationalColumnDeclaration("Supplier", "nvarchar", false), new RelationalColumnDeclaration("Amount", "decimal", false) };
        var captured = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (captured)
                {
                    captured.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        using var login = _fixture.ReaderLogin();
        var provider = ScratchFixture.NewProvider();
        var ok = await provider.ExecuteReadAsync(
            new RelationalReadRequest(_fixture.Context(login), new ApprovedQueryOperation(okSql, new[] { new RelationalParameter("po", RelationalValueType.String, Marker, 200) }, columns)), default);
        using var login2 = _fixture.ReaderLogin();
        var failed = await provider.ExecuteReadAsync(
            new RelationalReadRequest(_fixture.Context(login2), new ApprovedQueryOperation(failSql, new[] { new RelationalParameter("po", RelationalValueType.String, Marker, 200) }, columns)), default);

        Assert.True(ok.IsOk, ok.ErrorCode);
        Assert.Equal(RelationalErrorCodes.DbConversionFailed, failed.ErrorCode);
        Activity[] snapshot;
        lock (captured)
        {
            snapshot = captured.ToArray();
        }

        var forbiddenText = new[] { Marker, "PurchaseOrders", "CAST(", "SELECT", "Conversion failed", ScratchFixture.ReaderUser, _fixture.ReaderPasswordForLeakChecks, "Password=", "User ID=" };
        foreach (var activity in snapshot)
        {
            var text = string.Join('\n', new[] { activity.DisplayName, activity.OperationName, activity.StatusDescription ?? string.Empty }
                .Concat(activity.Tags.Select(t => t.Key + "=" + t.Value))
                .Concat(activity.TagObjects.Select(t => t.Key + "=" + t.Value))
                .Concat(activity.Baggage.Select(b => b.Key + "=" + b.Value))
                .Concat(activity.Events.Select(e => e.Name + "|" + string.Join(',', e.Tags.Select(t => t.Key + "=" + t.Value)))));
            foreach (var needle in forbiddenText)
            {
                Assert.DoesNotContain(needle, text, StringComparison.OrdinalIgnoreCase);
            }

            foreach (var key in activity.TagObjects.Select(t => t.Key).Concat(activity.Events.SelectMany(e => e.Tags.Select(t => t.Key))))
            {
                Assert.DoesNotContain(key, ForbiddenKeys, StringComparer.OrdinalIgnoreCase);
            }
        }
    }
}
