// File: SqlServerRelationalProvider.cs
// The SQL Server provider adapter (build-data-engine-relational; threat model R7-R16, R19-R21, R24, R30-R34, R37-R39, R41, R43, R49). This is the ONLY project under
// src/RelationalEngine that references Microsoft.Data.SqlClient. It implements the whole IRelationalProvider seam:
//   * ExecuteReadAsync: an approved query (typed parameters, declared result shape) or a read-table call (SQL built only from the declaration, live metadata
//     checked first: SCHEMA_DRIFT), streamed under the row, byte, cell and time limits; sensitive columns come back as "[redacted]" and are never read;
//   * DescribeSchemaAsync, IntrospectAsync, ProbeWriteRightsAsync: fixed metadata and permission queries (SqlServerMetadataQueries), metadata only, bounded;
//   * TestConnectionAsync: open, check the database, close, return a code and the elapsed time only.
//   * TestQueryAsync (project connections part b, SE-B04/SE-B12): one maker-written, already validated SELECT for a query test; schema from the reader, at most 10 rows, 50 columns, 200-character cells;
//     the names the statement reads are resolved first with an engine-authored OBJECT_ID lookup and anything that is not a table or a view (a synonym) is refused (OBJECT_TYPE_NOT_ALLOWED);
// Every call opens ONE session (SqlServerCallSession): one DNS lookup with every address checked against the target policy, a connection string built from typed
// fields with Pooling off, the fixed session settings, the DB_NAME() check, and a transaction that is ALWAYS rolled back (no end-of-transaction call other than the
// rollback exists in this project). Every SqlException is mapped to a RelationalErrorCodes code here; no driver exception, message, server name, login name, object
// name or parameter value crosses the seam or reaches a log (R10, R39). SqlClient's configurable retry is not enabled (R49). The provider does NOT re-validate an
// approved query template: the runtime validates before execution (R13), and the always-rollback transaction plus the read-only login are the backstops (R12).

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>The SQL Server provider adapter.</summary>
public sealed class SqlServerRelationalProvider : IRelationalProvider
{
    private readonly ILogger<SqlServerRelationalProvider> _logger;
    private readonly IHostAddressResolver _resolver;
    private readonly IPlatformFingerprintSource? _fingerprint;

    /// <summary>Creates the provider with no logging and the system resolver (tests, tools).</summary>
    public SqlServerRelationalProvider()
        : this(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver())
    {
    }

    /// <summary>Creates the provider for dependency injection.</summary>
    /// <param name="logger">The logger (ids and codes only).</param>
    public SqlServerRelationalProvider(ILogger<SqlServerRelationalProvider> logger)
        : this(logger, new SystemHostAddressResolver())
    {
    }

    /// <summary>Creates the provider with an explicit resolver (tests supply a counting or rebinding resolver).</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="resolver">The DNS seam.</param>
    public SqlServerRelationalProvider(ILogger<SqlServerRelationalProvider> logger, IHostAddressResolver resolver)
        : this(logger, resolver, null)
    {
    }

    /// <summary>Creates the provider with a platform fingerprint source (S1): the host's composition passes the real one, so an unreadable fingerprint refuses every connection.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="resolver">The DNS seam.</param>
    /// <param name="fingerprint">The platform fingerprint source, or null for a host that holds no platform database (tests and tools).</param>
    public SqlServerRelationalProvider(ILogger<SqlServerRelationalProvider> logger, IHostAddressResolver resolver, IPlatformFingerprintSource? fingerprint)
    {
        _logger = logger;
        _resolver = resolver;
        _fingerprint = fingerprint;
    }

    /// <summary>TEST SEAM (internal, visible to the test project only): the database name DB_NAME() must equal instead of the configured one. Null in production.</summary>
    internal string? ExpectedDatabaseOverrideForTests { get; init; }

    /// <summary>TEST SEAM (internal, visible to the test project only; documented in the threat model, section 12, QA-B08): replaces the fixed post-login identity query, to prove that a failing or empty identity query refuses the connection (S1). Null in production: no configuration, environment variable or request can set it.</summary>
    internal string? IdentityQueryOverrideForTests { get; init; }

    /// <inheritdoc/>
    public string ProviderName => RelationalConstants.SqlServerProvider;

    /// <inheritdoc/>
    /// <remarks>True: the adapter is complete, so the connector catalog reports Relational Available for a Runner that composes it.</remarks>
    public bool IsOperational => true;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the statement and its typed parameters before connecting (an approved query as given; a read-table call from the declaration only); a value that does not fit is invalid_arguments.
    /// 2. Open the session (policy, DNS once, TLS, login, DB_NAME check, always-rollback transaction).
    /// 3. For read-table, compare the declared columns with the live object by OBJECT_ID (SCHEMA_DRIFT) before reading.
    /// 4. Execute and stream under the limits; map every failure to a code; the session rolls back and closes on the way out.
    /// </remarks>
    public async Task<RelationalReadResult> ExecuteReadAsync(RelationalReadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = request.Context;
        string sql;
        IReadOnlyList<SqlParameter> parameters;
        IReadOnlyList<RelationalColumnDeclaration> columns;
        ReadTableOperation? tableOperation = null;
        IReadOnlyList<string> readsFrom = Array.Empty<string>();
        switch (request.Operation)
        {
            case ApprovedQueryOperation query:
            {
                var built = new List<SqlParameter>();
                foreach (var parameter in query.Parameters)
                {
                    var created = SqlServerParameters.CreateApproved(parameter);
                    if (created is null || built.Any(b => string.Equals(b.ParameterName, created.ParameterName, StringComparison.Ordinal)))
                    {
                        return RelationalReadResult.Fail(RelationalErrorCodes.InvalidArguments);
                    }

                    built.Add(created);
                }

                if (string.IsNullOrWhiteSpace(query.Template) || query.Columns.Count == 0)
                {
                    return RelationalReadResult.Fail(RelationalErrorCodes.InvalidArguments);
                }

                sql = query.Template;
                parameters = built;
                columns = query.Columns;
                readsFrom = query.ReadsFrom ?? Array.Empty<string>();
                break;
            }

            case ReadTableOperation table:
            {
                var built = ReadTableSqlBuilder.Build(table, context.Limits.EffectiveCap + 1);
                if (built.Statement is null)
                {
                    return RelationalReadResult.Fail(built.ErrorCode ?? RelationalErrorCodes.InvalidArguments);
                }

                sql = built.Statement.Sql;
                parameters = built.Statement.Parameters;
                columns = built.Statement.ResultColumns;
                tableOperation = table;
                break;
            }

            default:
                return RelationalReadResult.Fail(RelationalErrorCodes.InvalidArguments);
        }

        var open = await SqlServerCallSession.OpenAsync(context, _resolver, _logger, cancellationToken, ExpectedDatabaseOverrideForTests, _fingerprint, IdentityQueryOverrideForTests).ConfigureAwait(false);
        if (open.Session is null)
        {
            return RelationalReadResult.Fail(open.ErrorCode!);
        }

        await using var session = open.Session;
        try
        {
            var typeCode = await CheckReadsFromAsync(session, readsFrom, context.Limits.TimeoutSeconds).ConfigureAwait(false);
            if (typeCode is not null)
            {
                return RelationalReadResult.Fail(typeCode);
            }

            if (tableOperation is not null)
            {
                var drift = await CheckDriftAsync(session, tableOperation, context.Limits.TimeoutSeconds).ConfigureAwait(false);
                if (drift is not null)
                {
                    return RelationalReadResult.Fail(drift);
                }
            }

            await using var command = session.CreateCommand(sql, context.Limits.TimeoutSeconds);
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(parameter);
            }

            var result = await SqlServerRowStreamer.ReadAsync(command, columns, context.Limits, session.Token).ConfigureAwait(false);
            _logger.LogInformation("Relational read for connection {ConnectionId}: {Rows} row(s), truncated={Truncated}, code={Code}.", context.ConnectionId, result.Records.Count, result.Truncated, result.ErrorCode ?? "OK");
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return RelationalReadResult.Fail(MapFailure(ex, session, context.ConnectionId, cancellationToken));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an empty template; build the typed parameters before connecting (a value that does not fit is invalid_arguments).
    /// 2. Open the session through SqlServerCallSession (the only open path: policy, DNS once, TLS, login, identity guard, read intent, cost governor, always-rollback transaction).
    /// 3. Resolve every name the statement reads with a bound OBJECT_ID lookup; anything that is not a table or a view is refused before the statement runs (SE-B12).
    /// 4. Read the schema and at most the capped rows (SE-B04); map every failure to a code (SE-B05: no driver message is read); the session rolls back and closes on the way out.
    /// </remarks>
    public async Task<QueryTestReadResult> TestQueryAsync(RelationalCallContext context, QueryTestStatement statement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(statement);
        if (string.IsNullOrWhiteSpace(statement.Template))
        {
            return QueryTestReadResult.Fail(RelationalErrorCodes.InvalidArguments);
        }

        var built = new List<SqlParameter>();
        foreach (var parameter in statement.Parameters)
        {
            var created = SqlServerParameters.CreateApproved(parameter);
            if (created is null || built.Any(b => string.Equals(b.ParameterName, created.ParameterName, StringComparison.Ordinal)))
            {
                return QueryTestReadResult.Fail(RelationalErrorCodes.InvalidArguments);
            }

            built.Add(created);
        }

        var open = await SqlServerCallSession.OpenAsync(context, _resolver, _logger, cancellationToken, ExpectedDatabaseOverrideForTests, _fingerprint, IdentityQueryOverrideForTests).ConfigureAwait(false);
        if (open.Session is null)
        {
            return QueryTestReadResult.Fail(open.ErrorCode!);
        }

        await using var session = open.Session;
        try
        {
            var typeCode = await CheckReadsFromAsync(session, statement.ReadsFrom, context.Limits.TimeoutSeconds).ConfigureAwait(false);
            if (typeCode is not null)
            {
                return QueryTestReadResult.Fail(typeCode);
            }

            await using var command = session.CreateCommand(statement.Template, context.Limits.TimeoutSeconds);
            foreach (var parameter in built)
            {
                command.Parameters.Add(parameter);
            }

            var result = await SqlServerQueryTestReader.ReadAsync(command, statement, session.Token).ConfigureAwait(false);
            _logger.LogInformation("Relational query test for connection {ConnectionId}: {Columns} column(s), {Rows} row(s), truncated={Truncated}.", context.ConnectionId, result.Columns.Count, result.Rows.Count, result.Truncated);
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return QueryTestReadResult.Fail(MapFailure(ex, session, context.ConnectionId, cancellationToken));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an empty or oversized object list; open the session.
    /// 2. For each declared object run the fixed columns query with bound schema, name and quoted two-part name (an identifier that cannot be quoted is simply not found).
    /// 3. Return one entry per declared object (Found false when the login sees no such table or view); never other objects (R17).
    /// </remarks>
    public async Task<DescribeSchemaResult> DescribeSchemaAsync(DescribeSchemaRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Objects.Count is 0 or > 200)
        {
            return DescribeSchemaResult.Fail(RelationalErrorCodes.InvalidArguments);
        }

        var open = await SqlServerCallSession.OpenAsync(request.Context, _resolver, _logger, cancellationToken, ExpectedDatabaseOverrideForTests, _fingerprint, IdentityQueryOverrideForTests).ConfigureAwait(false);
        if (open.Session is null)
        {
            return DescribeSchemaResult.Fail(open.ErrorCode!);
        }

        await using var session = open.Session;
        try
        {
            var described = new List<DescribedObject>();
            foreach (var declared in request.Objects)
            {
                var columns = await ReadObjectColumnsAsync(session, declared.Schema, declared.Name, request.Context.Limits.TimeoutSeconds).ConfigureAwait(false);
                described.Add(new DescribedObject(declared.Schema, declared.Name, columns.Count > 0, columns.Select(c => new DescribedColumn(c.Name, c.Type, c.Nullable)).ToList()));
            }

            return new DescribeSchemaResult(described, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return DescribeSchemaResult.Fail(MapFailure(ex, session, request.Context.ConnectionId, cancellationToken));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open the session; run the fixed introspection query asking for at most MaxObjects + 1 objects.
    /// 2. Group the rows by object; enforce the schema, object and per-object column bounds, keeping only readable column types; set the truncation code of the bound that cut the listing.
    /// 3. On the wall-clock deadline return what was read with the TIME code; stop early with Cancel() before closing the reader.
    /// </remarks>
    public async Task<IntrospectionResult> IntrospectAsync(IntrospectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var bounds = request.Bounds;
        var open = await SqlServerCallSession.OpenAsync(request.Context, _resolver, _logger, cancellationToken, ExpectedDatabaseOverrideForTests, _fingerprint, IdentityQueryOverrideForTests).ConfigureAwait(false);
        if (open.Session is null)
        {
            return IntrospectionResult.Fail(open.ErrorCode!);
        }

        await using var session = open.Session;
        var objects = new List<IntrospectedObject>();
        string? truncationCode = null;
        var finished = false;
        SqlCommand? command = null;
        SqlDataReader? reader = null;
        try
        {
            command = session.CreateCommand(SqlServerMetadataQueries.Introspection, request.Context.Limits.TimeoutSeconds);
            command.Parameters.Add(new SqlParameter { ParameterName = "@objectLimit", SqlDbType = System.Data.SqlDbType.Int, Value = bounds.MaxObjects + 1 });
            reader = await command.ExecuteReaderAsync(session.Token).ConfigureAwait(false);
            var schemas = new HashSet<string>(StringComparer.Ordinal);
            var skippedSchemas = new HashSet<string>(StringComparer.Ordinal);
            (string Schema, string Name)? current = null;
            var isView = false;
            var isIndexedView = false;
            var columns = new List<IntrospectedColumn>();
            var columnsSeen = 0;
            var skipCurrent = false;
            var objectCount = 0;

            void Flush()
            {
                if (current is { } c && !skipCurrent)
                {
                    objects.Add(new IntrospectedObject(c.Schema, c.Name, isView, columns.ToList(), isIndexedView ? IntrospectedObjectKinds.IndexedView : isView ? IntrospectedObjectKinds.View : IntrospectedObjectKinds.Table));
                }

                columns.Clear();
                columnsSeen = 0;
            }

            while (await reader.ReadAsync(session.Token).ConfigureAwait(false))
            {
                var schema = reader.GetString(0);
                var name = reader.GetString(1);
                if (current is null || !string.Equals(current.Value.Schema, schema, StringComparison.Ordinal) || !string.Equals(current.Value.Name, name, StringComparison.Ordinal))
                {
                    Flush();
                    objectCount++;
                    if (objectCount > bounds.MaxObjects)
                    {
                        truncationCode = "OBJECTS";
                        current = null;
                        break;
                    }

                    current = (schema, name);
                    isView = string.Equals(reader.GetString(2).Trim(), "V", StringComparison.Ordinal);
                    isIndexedView = isView && reader.GetInt32(7) == 1;
                    skipCurrent = false;
                    if (!schemas.Contains(schema))
                    {
                        if (schemas.Count >= bounds.MaxSchemas)
                        {
                            truncationCode ??= "SCHEMAS";
                            skippedSchemas.Add(schema);
                            skipCurrent = true;
                        }
                        else
                        {
                            schemas.Add(schema);
                        }
                    }
                }

                if (skipCurrent)
                {
                    continue;
                }

                columnsSeen++;
                if (columnsSeen > bounds.MaxColumnsPerObject)
                {
                    truncationCode ??= "COLUMNS";
                    continue;
                }

                var type = SqlServerRowStreamer.NormalizeType(reader.GetString(4));
                if (SqlServerRowStreamer.IsReadableType(type))
                {
                    columns.Add(new IntrospectedColumn(reader.GetString(3), type, reader.GetBoolean(5), reader.GetInt32(6) == 1));
                }
            }

            if (current is not null)
            {
                Flush();
            }

            finished = truncationCode != "OBJECTS";
            _logger.LogInformation("Relational introspection for connection {ConnectionId}: {Objects} object(s), truncation={Code}.", request.Context.ConnectionId, objects.Count, truncationCode ?? "none");
            return new IntrospectionResult(objects, truncationCode is not null, truncationCode, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (session.DeadlineExpired(cancellationToken) && ex is OperationCanceledException or SqlException)
            {
                _logger.LogWarning("Relational introspection for connection {ConnectionId} reached its time bound after {Objects} object(s).", request.Context.ConnectionId, objects.Count);
                return new IntrospectionResult(objects, true, "TIME", null);
            }

            return IntrospectionResult.Fail(MapFailure(ex, session, request.Context.ConnectionId, cancellationToken));
        }
        finally
        {
            if (reader is not null)
            {
                if (!finished)
                {
                    try
                    {
                        command?.Cancel();
                    }
                    catch (Exception)
                    {
                        // The session's rollback and close end the server-side work.
                    }
                }

                try
                {
                    await reader.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // A reader that cannot drain after a cancel is released by closing the connection.
                }
            }

            if (command is not null)
            {
                await command.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open the session (the always-rollback transaction wraps the probe).
    /// 2. Run the one fixed permission query (numbers only); it attempts and creates nothing.
    /// 3. Map the numbers to warning codes: write, alter, execute, sysadmin, other databases. Warnings never block a test.
    /// </remarks>
    public async Task<WriteRightsResult> ProbeWriteRightsAsync(RelationalCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var open = await SqlServerCallSession.OpenAsync(context, _resolver, _logger, cancellationToken, ExpectedDatabaseOverrideForTests, _fingerprint, IdentityQueryOverrideForTests).ConfigureAwait(false);
        if (open.Session is null)
        {
            return new WriteRightsResult(Array.Empty<string>(), open.ErrorCode);
        }

        await using var session = open.Session;
        try
        {
            await using var command = session.CreateCommand(SqlServerMetadataQueries.WriteRights, context.Limits.TimeoutSeconds);
            await using var reader = await command.ExecuteReaderAsync(session.Token).ConfigureAwait(false);
            if (!await reader.ReadAsync(session.Token).ConfigureAwait(false))
            {
                return new WriteRightsResult(Array.Empty<string>(), RelationalErrorCodes.DbQueryFailed);
            }

            var v = Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetInt32(i)).ToArray();
            var sysadmin = v[0] == 1;
            var dbOwner = v[1] == 1;
            var warnings = new List<string>();
            if (sysadmin || dbOwner || v[2] == 1 || v[4] == 1 || v[5] == 1 || v[6] == 1 || v[11] > 0)
            {
                warnings.Add(WriteRightWarnings.LoginCanWrite);
            }

            if (sysadmin || dbOwner || v[3] == 1 || v[7] == 1 || v[8] == 1 || v[10] == 1)
            {
                warnings.Add(WriteRightWarnings.LoginCanAlter);
            }

            if (sysadmin || dbOwner || v[9] == 1)
            {
                warnings.Add(WriteRightWarnings.LoginCanExecute);
            }

            if (sysadmin)
            {
                warnings.Add(WriteRightWarnings.LoginIsSysadmin);
            }

            if (sysadmin || v[12] == 1 || v[13] > 0)
            {
                warnings.Add(WriteRightWarnings.LoginCanReachOtherDatabases);
            }

            _logger.LogInformation("Relational write-right probe for connection {ConnectionId}: {Count} warning(s).", context.ConnectionId, warnings.Count);
            return new WriteRightsResult(warnings, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new WriteRightsResult(Array.Empty<string>(), MapFailure(ex, session, context.ConnectionId, cancellationToken));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Time the whole attempt.
    /// 2. Open the session: policy, one DNS lookup, TLS, login, DB_NAME check, transaction; then roll back and close at once.
    /// 3. Return OK or the stable code and the elapsed milliseconds; never a version, banner, address or error text (R32).
    /// </remarks>
    public async Task<ProviderTestOutcome> TestConnectionAsync(RelationalCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var open = await SqlServerCallSession.OpenAsync(context, _resolver, _logger, cancellationToken, ExpectedDatabaseOverrideForTests, _fingerprint, IdentityQueryOverrideForTests).ConfigureAwait(false);
        if (open.Session is not null)
        {
            await open.Session.DisposeAsync().ConfigureAwait(false);
            return new ProviderTestOutcome(ProviderTestOutcome.Ok, watch.ElapsedMilliseconds);
        }

        return new ProviderTestOutcome(open.ErrorCode!, watch.ElapsedMilliseconds);
    }

    /// <summary>SE-B12: resolves each name the statement reads with an engine-authored, parameterised OBJECT_ID lookup and refuses anything that is not a table or a view (a synonym can point to another database or a linked server).</summary>
    /// <param name="session">The open session.</param>
    /// <param name="names">The names as written (at most 100; more is refused QUERY_NOT_READ_ONLY); empty skips the check.</param>
    /// <param name="timeoutSeconds">The command timeout.</param>
    /// <returns>Null when every name is a table or a view; DB_OBJECT_NOT_FOUND when one resolves to nothing the login can see; OBJECT_TYPE_NOT_ALLOWED for any other type.</returns>
    private static async Task<string?> CheckReadsFromAsync(SqlServerCallSession session, IReadOnlyList<string> names, int timeoutSeconds)
    {
        if (names.Count > 100)
        {
            // Defence in depth: the validator already refuses a statement with more than 100 distinct names; never run one whose names would go unchecked.
            return RelationalErrorCodes.QueryNotReadOnly;
        }

        foreach (var name in names)
        {
            await using var command = session.CreateCommand(SqlServerMetadataQueries.ObjectTypeByName, timeoutSeconds);
            command.Parameters.Add(new SqlParameter { ParameterName = "@name", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 300, Value = name.Length > 300 ? name[..300] : name });
            var type = await command.ExecuteScalarAsync(session.Token).ConfigureAwait(false) as string;
            if (type is null)
            {
                return RelationalErrorCodes.DbObjectNotFound;
            }

            if (type.Trim() is not ("U" or "V"))
            {
                return RelationalErrorCodes.ObjectTypeNotAllowed;
            }
        }

        return null;
    }

    /// <summary>Reads the live columns of one object through the fixed metadata query.</summary>
    /// <param name="session">The open session.</param>
    /// <param name="schema">The schema (bound as a value).</param>
    /// <param name="name">The object name (bound as a value).</param>
    /// <param name="timeoutSeconds">The command timeout.</param>
    /// <returns>The columns in column order; empty when the object is not visible or the identifier cannot be quoted.</returns>
    private static async Task<List<(string Name, string Type, bool Nullable)>> ReadObjectColumnsAsync(SqlServerCallSession session, string schema, string name, int timeoutSeconds)
    {
        var result = new List<(string, string, bool)>();
        var quotedSchema = ReadTableSqlBuilder.QuoteIdentifier(schema);
        var quotedName = ReadTableSqlBuilder.QuoteIdentifier(name);
        if (quotedSchema is null || quotedName is null)
        {
            return result;
        }

        await using var command = session.CreateCommand(SqlServerMetadataQueries.ObjectColumns, timeoutSeconds);
        command.Parameters.Add(new SqlParameter { ParameterName = "@twoPartName", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 300, Value = quotedSchema + "." + quotedName });
        command.Parameters.Add(new SqlParameter { ParameterName = "@schema", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 128, Value = schema });
        command.Parameters.Add(new SqlParameter { ParameterName = "@object", SqlDbType = System.Data.SqlDbType.NVarChar, Size = 128, Value = name });
        await using var reader = await command.ExecuteReaderAsync(session.Token).ConfigureAwait(false);
        while (await reader.ReadAsync(session.Token).ConfigureAwait(false) && result.Count < 1000)
        {
            result.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
        }

        return result;
    }

    /// <summary>Compares the declared columns of a read-table call with the live object (R8).</summary>
    /// <param name="session">The open session.</param>
    /// <param name="operation">The read-table operation.</param>
    /// <param name="timeoutSeconds">The command timeout.</param>
    /// <returns>Null when the object and every declared column exist with the declared type, else SCHEMA_DRIFT.</returns>
    private static async Task<string?> CheckDriftAsync(SqlServerCallSession session, ReadTableOperation operation, int timeoutSeconds)
    {
        var live = await ReadObjectColumnsAsync(session, operation.Schema, operation.Object, timeoutSeconds).ConfigureAwait(false);
        if (live.Count == 0)
        {
            return RelationalErrorCodes.SchemaDrift;
        }

        var byName = live.ToDictionary(c => c.Name, c => SqlServerRowStreamer.NormalizeType(c.Type), StringComparer.Ordinal);
        foreach (var declared in operation.DeclaredColumns)
        {
            if (!byName.TryGetValue(declared.Name, out var type) || !string.Equals(type, SqlServerRowStreamer.NormalizeType(declared.SqlType), StringComparison.Ordinal))
            {
                return RelationalErrorCodes.SchemaDrift;
            }
        }

        return null;
    }

    /// <summary>Maps any exception raised during a call to a stable code; a caller cancellation is rethrown, the wall-clock deadline is DB_TIMEOUT (R10, R21).</summary>
    /// <param name="exception">The exception; its message is never read or logged.</param>
    /// <param name="session">The session (to tell the deadline from the caller).</param>
    /// <param name="connectionId">The connection id for logging.</param>
    /// <param name="callerToken">The caller's token.</param>
    /// <returns>The stable code.</returns>
    private string MapFailure(Exception exception, SqlServerCallSession session, Guid connectionId, CancellationToken callerToken)
    {
        if (callerToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(callerToken);
        }

        if (session.DeadlineExpired(callerToken))
        {
            _logger.LogWarning("Relational call for connection {ConnectionId} reached its wall-clock deadline; mapped to {Code}.", connectionId, RelationalErrorCodes.DbTimeout);
            return RelationalErrorCodes.DbTimeout;
        }

        if (exception is SqlException sql)
        {
            var code = SqlServerErrorMapper.Map(sql);
            SqlServerErrorMapper.Log(_logger, sql, code, connectionId);
            return code;
        }

        if (exception is OperationCanceledException)
        {
            return RelationalErrorCodes.DbTimeout;
        }

        _logger.LogError("Relational call for connection {ConnectionId} raised {ExceptionType}; mapped to {Code}.", connectionId, exception.GetType().Name, RelationalErrorCodes.DbQueryFailed);
        return RelationalErrorCodes.DbQueryFailed;
    }
}
