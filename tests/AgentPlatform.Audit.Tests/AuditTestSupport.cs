// File: AuditTestSupport.cs
// Test support for the audit component: a harness that builds the REAL store, writer, verifier, purge job and coalescer over the test database on a chain
// of its own (so a test that tampers with rows or purges them can never disturb the shared chain other tests and hosts append to), a privileged connection
// for tampering and cleanup (the test database login is db_owner/sysadmin, to whom the app_role DENY does not apply), a manual clock and a capture of the
// structured audit log. Nothing here fakes the thing under test: rows are written by SqlAuditStore and read back from SQL Server.

using System.Collections.Concurrent;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Tests;

/// <summary>A clock a test moves by hand.</summary>
public sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now;

    /// <summary>Creates the clock.</summary>
    /// <param name="start">The start time (default: now).</param>
    public FakeTime(DateTimeOffset? start = null) => _now = start ?? DateTimeOffset.UtcNow;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Captures every structured log record as (category, level, properties).</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<(string Category, LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> Properties, string Message)> _records = new();

    /// <summary>Gets every record captured so far.</summary>
    public IReadOnlyList<(string Category, LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> Properties, string Message)> Records => _records.ToArray();

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Capture : ILogger
    {
        private readonly CapturingLoggerProvider _owner;
        private readonly string _category;

        public Capture(CapturingLoggerProvider owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var props = state is IReadOnlyList<KeyValuePair<string, object?>> list ? list.ToArray() : Array.Empty<KeyValuePair<string, object?>>();
            _owner._records.Enqueue((_category, logLevel, props, formatter(state, exception)));
        }
    }
}

/// <summary>The event types the tests write.</summary>
public sealed class TestEventTypes : IAuditEventTypeProvider
{
    /// <summary>The test category.</summary>
    public const string Category = "testing";

    /// <summary>The main test event type.</summary>
    public const string Main = "test.event";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            Main,
            Category,
            AuditAttributeSpec.Text("note", 200, loggable: true),
            AuditAttributeSpec.Text("hidden", 100),
            AuditAttributeSpec.Integer("count", loggable: true),
            AuditAttributeSpec.Flag("ok", loggable: true),
            AuditAttributeSpec.Identifier("someId"),
            AuditAttributeSpec.Digest("digest")),
        AuditEventTypeDefinition.Of("test.failure", Category, AuditAttributeSpec.Text("path", 100, loggable: true), AuditAttributeSpec.Integer("suppressedCount", loggable: true)),
    };
}

/// <summary>The real audit services over the test database on a private chain.</summary>
public sealed class AuditHarness : IDisposable
{
    private static int _nextChain = Random.Shared.Next(10_000, 1_000_000_000);

    private AuditHarness(int chainId, AuditOptions options, IAuditConnectionFactory connections, FakeTime time)
    {
        ChainId = chainId;
        Options = options;
        Connections = connections;
        Time = time;
        Catalog = new AuditEventTypeCatalog();
        Catalog.Register(new AuditCoreEventTypes());
        Catalog.Register(new TestEventTypes());
        var info = new AuditServiceInfo("test-machine", 4242, "audit-tests", "1.2.3");
        Builder = new AuditCallerContextBuilder(info);
        Context = new AuditCallerContextAccessor(Builder);
        Store = new SqlAuditStore(connections, options);
        Factory = new AuditDraftFactory(Catalog, Context, time);
        var loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        RecordLogger = new AuditRecordLogger(loggerFactory);
        Writer = new AuditWriter(Factory, Store, RecordLogger);
        Verifier = new AuditVerifier(Store, options);
        Purge = new AuditPurgeJob(Store, Factory, RecordLogger, options, time);
        Coalescer = new AuditCoalescingWriter(Writer, options, time, loggerFactory.CreateLogger<AuditCoalescingWriter>(), Context);
    }

    /// <summary>Gets the private chain id.</summary>
    public int ChainId { get; }

    /// <summary>Gets the settings.</summary>
    public AuditOptions Options { get; }

    /// <summary>Gets the connection factory.</summary>
    public IAuditConnectionFactory Connections { get; }

    /// <summary>Gets the clock.</summary>
    public FakeTime Time { get; }

    /// <summary>Gets the catalog.</summary>
    public AuditEventTypeCatalog Catalog { get; }

    /// <summary>Gets the context builder.</summary>
    public AuditCallerContextBuilder Builder { get; }

    /// <summary>Gets the ambient context accessor.</summary>
    public AuditCallerContextAccessor Context { get; }

    /// <summary>Gets the store.</summary>
    public SqlAuditStore Store { get; }

    /// <summary>Gets the draft factory.</summary>
    public AuditDraftFactory Factory { get; }

    /// <summary>Gets the structured record logger.</summary>
    public AuditRecordLogger RecordLogger { get; }

    /// <summary>Gets the log capture.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>Gets the writer.</summary>
    public AuditWriter Writer { get; }

    /// <summary>Gets the verifier.</summary>
    public AuditVerifier Verifier { get; }

    /// <summary>Gets the purge job.</summary>
    public AuditPurgeJob Purge { get; }

    /// <summary>Gets the coalescing writer.</summary>
    public AuditCoalescingWriter Coalescer { get; }

    /// <summary>Creates a harness on a fresh private chain.</summary>
    /// <param name="configure">Optional changes to the settings.</param>
    /// <param name="connections">An optional connection factory (default: the test database).</param>
    /// <param name="time">An optional clock.</param>
    /// <returns>The harness.</returns>
    public static AuditHarness Create(Action<AuditOptions>? configure = null, IAuditConnectionFactory? connections = null, FakeTime? time = null)
    {
        var options = new AuditOptions { ChainId = Interlocked.Increment(ref _nextChain), ChainLockTimeoutMs = 20_000 };
        configure?.Invoke(options);
        options.Validate();
        return new AuditHarness(options.ChainId, options, connections ?? TestConnections.Default(), time ?? new FakeTime());
    }

    /// <summary>Appends a simple test event.</summary>
    /// <param name="note">The note attribute.</param>
    /// <param name="occurredAt">An optional event time.</param>
    /// <returns>A task.</returns>
    public Task AppendAsync(string note = "n", DateTimeOffset? occurredAt = null) => Writer.AppendAsync(new AuditEvent
    {
        Category = TestEventTypes.Category,
        EventType = TestEventTypes.Main,
        OccurredAt = occurredAt,
        Attributes = new Dictionary<string, object?> { ["note"] = note },
    });

    /// <summary>Reads every row of the private chain in sequence order.</summary>
    /// <returns>The rows.</returns>
    public async Task<List<AuditRecord>> RowsAsync()
    {
        var rows = new List<AuditRecord>();
        await foreach (var row in Store.ReadChainAsync(ChainId, null, null, CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Runs a statement as the test database login (not subject to the app_role DENY) for tampering and cleanup.</summary>
    /// <param name="sql">The statement; @c is the chain id.</param>
    /// <param name="parameters">Extra parameters.</param>
    /// <returns>Rows affected.</returns>
    public async Task<int> PrivilegedAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@c", ChainId);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    /// <summary>Deletes the private chain's rows and anchors.</summary>
    public void Dispose()
    {
        PrivilegedAsync("DELETE FROM audit.AuditEvents WHERE ChainId = @c; DELETE FROM audit.AuditPurgeAnchors WHERE ChainId = @c;").GetAwaiter().GetResult();
    }
}

/// <summary>Connection factories for the tests.</summary>
public static class TestConnections
{
    /// <summary>Gets the factory for the test database.</summary>
    /// <returns>The factory.</returns>
    public static IAuditConnectionFactory Default() => new ConfiguredAuditConnectionFactory(() => TestDatabase.ConnectionString());
}

/// <summary>A connection factory that can be switched off, as a database that is not up yet.</summary>
public sealed class SwitchableConnections : IAuditConnectionFactory
{
    private readonly IAuditConnectionFactory _inner = TestConnections.Default();

    /// <summary>Gets or sets whether the database is reachable.</summary>
    public volatile bool Up;

    /// <summary>Gets how many open attempts were refused.</summary>
    public int Refused;

    /// <inheritdoc/>
    public Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        if (!Up)
        {
            Interlocked.Increment(ref Refused);
            throw new InvalidOperationException("The database is not reachable yet.");
        }

        return _inner.OpenAsync(cancellationToken);
    }
}
