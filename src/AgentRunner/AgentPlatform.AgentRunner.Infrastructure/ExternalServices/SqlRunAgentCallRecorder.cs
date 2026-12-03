// File: SqlRunAgentCallRecorder.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 section 8, migration 0086). The Runner's writer of execution.RunAgentCalls, over the platform connection string with parameterized commands only.
// It follows the write pattern the migration header names: INSERT as working (or directly as refused with the code), then ONE conditional UPDATE ("... WHERE State = 'working'") to completed or failed; a terminal row is never
// touched again (the table's trigger refuses it). A retried activity attempt first DELETEs its node's rows for the run (ClearAsync) and writes its own.
// It stores only ids, the kind, the depth, the state, an upper-case code, token counts, cost and times: never a prompt, an input, an output or a secret (the table has no column for one).
// BEST EFFORT: a failed write (a missing run row in a test, a trigger refusal, a lost connection) is logged with the exception type and the SQL error number and is swallowed, so a failing record never fails the step.

using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>Writes execution.RunAgentCalls rows.</summary>
public sealed class SqlRunAgentCallRecorder : IRunAgentCallRecorder
{
    private const decimal MaxCost = 999999.9999m;

    private readonly string _connectionString;
    private readonly ILogger<SqlRunAgentCallRecorder> _logger;

    /// <summary>Creates the recorder.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="logger">Logger (NLog behind ILogger); exception types and SQL error numbers only.</param>
    public SqlRunAgentCallRecorder(string connectionString, ILogger<SqlRunAgentCallRecorder> logger)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one DELETE of the run's rows for this node (a single statement, so the parent links between the rows do not block it); a failure is logged.</remarks>
    public Task ClearAsync(Guid runId, string nodeId, CancellationToken cancellationToken) =>
        ExecuteAsync(
            "DELETE FROM execution.RunAgentCalls WHERE RunId = @RunId AND NodeId = @NodeId;",
            command =>
            {
                command.Parameters.AddWithValue("@RunId", runId);
                command.Parameters.AddWithValue("@NodeId", nodeId);
            },
            "clear",
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: INSERT the row as working with no end time; a failure is logged.</remarks>
    public Task StartAsync(AgentCallStart start, CancellationToken cancellationToken) =>
        ExecuteAsync(
            @"INSERT INTO execution.RunAgentCalls (RunId, NodeId, CallId, ParentCallId, TenantId, ProjectId, AgentId, AgentVersionId, Kind, Depth, State, RefusalCode, StartedAt, EndedAt)
              VALUES (@RunId, @NodeId, @CallId, @ParentCallId, @TenantId, @ProjectId, @AgentId, @AgentVersionId, @Kind, @Depth, N'working', NULL, @StartedAt, NULL);",
            command => AddIdentity(command, start),
            "start",
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: one UPDATE guarded by State = working; the end time is never before the start time; tokens and cost are clamped to the column ranges; the code is kept only when it is upper-case letters, digits and underscores.</remarks>
    public Task FinishAsync(AgentCallFinish finish, CancellationToken cancellationToken) =>
        ExecuteAsync(
            @"UPDATE execution.RunAgentCalls
              SET State = @State, RefusalCode = @RefusalCode, InputTokens = @InputTokens, OutputTokens = @OutputTokens, Cost = @Cost,
                  EndedAt = CASE WHEN @EndedAt < StartedAt THEN StartedAt ELSE @EndedAt END
              WHERE RunId = @RunId AND NodeId = @NodeId AND CallId = @CallId AND State = N'working';",
            command =>
            {
                command.Parameters.AddWithValue("@RunId", finish.RunId);
                command.Parameters.AddWithValue("@NodeId", finish.NodeId);
                command.Parameters.AddWithValue("@CallId", finish.CallId);
                command.Parameters.AddWithValue("@State", finish.State);
                command.Parameters.AddWithValue("@RefusalCode", (object?)SafeCode(finish.RefusalCode) ?? DBNull.Value);
                command.Parameters.AddWithValue("@InputTokens", ClampTokens(finish.InputTokens));
                command.Parameters.AddWithValue("@OutputTokens", ClampTokens(finish.OutputTokens));
                command.Parameters.AddWithValue("@Cost", ClampCost(finish.CostUsd));
                command.Parameters.AddWithValue("@EndedAt", finish.EndedAt);
            },
            "finish",
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: INSERT the row directly as refused, with the code, ended at the moment it started (no callee ran, so no tokens).</remarks>
    public Task RecordRefusedAsync(AgentCallStart start, string refusalCode, CancellationToken cancellationToken) =>
        ExecuteAsync(
            @"INSERT INTO execution.RunAgentCalls (RunId, NodeId, CallId, ParentCallId, TenantId, ProjectId, AgentId, AgentVersionId, Kind, Depth, State, RefusalCode, StartedAt, EndedAt)
              VALUES (@RunId, @NodeId, @CallId, @ParentCallId, @TenantId, @ProjectId, @AgentId, @AgentVersionId, @Kind, @Depth, N'refused', @RefusalCode, @StartedAt, @StartedAt);",
            command =>
            {
                AddIdentity(command, start);
                command.Parameters.AddWithValue("@RefusalCode", (object?)SafeCode(refusalCode) ?? DBNull.Value);
            },
            "refused",
            cancellationToken);

    /// <summary>Adds the identity parameters of a row.</summary>
    /// <param name="command">The command.</param>
    /// <param name="start">The row identity.</param>
    private static void AddIdentity(SqlCommand command, AgentCallStart start)
    {
        command.Parameters.AddWithValue("@RunId", start.RunId);
        command.Parameters.AddWithValue("@NodeId", start.NodeId);
        command.Parameters.AddWithValue("@CallId", start.CallId);
        command.Parameters.AddWithValue("@ParentCallId", (object?)start.ParentCallId ?? DBNull.Value);
        command.Parameters.AddWithValue("@TenantId", start.TenantId);
        command.Parameters.AddWithValue("@ProjectId", (object?)start.ProjectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@AgentId", start.AgentId);
        command.Parameters.AddWithValue("@AgentVersionId", start.AgentVersionId);
        command.Parameters.AddWithValue("@Kind", start.Kind);
        command.Parameters.AddWithValue("@Depth", start.Depth);
        command.Parameters.AddWithValue("@StartedAt", start.StartedAt);
    }

    /// <summary>Runs one command; a failure is logged and swallowed (best effort), a cancel is rethrown.</summary>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="bind">Adds the parameters.</param>
    /// <param name="what">Which write this is (for the log).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the statement ran or the failure was logged.</returns>
    private async Task ExecuteAsync(string sql, Action<SqlCommand> bind, string what, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new SqlCommand(sql, connection);
            bind(command);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The agent call record ({Write}) could not be written ({ExceptionType}, sql error {SqlError}); the step is not affected.", what, ex.GetType().Name, (ex as SqlException)?.Number);
        }
    }

    /// <summary>Keeps a code only when the table's check would accept it.</summary>
    /// <param name="code">The code, or null.</param>
    /// <returns>The code, or null when it is empty or holds anything other than upper-case letters, digits and underscores (never free text).</returns>
    private static string? SafeCode(string? code) =>
        !string.IsNullOrEmpty(code) && code.Length <= 50 && code.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') ? code : null;

    /// <summary>Clamps a token count to the INT column.</summary>
    /// <param name="tokens">The count.</param>
    /// <returns>Between 0 and int.MaxValue.</returns>
    private static int ClampTokens(long tokens) => (int)Math.Clamp(tokens, 0, int.MaxValue);

    /// <summary>Rounds and clamps a cost to DECIMAL(10,4).</summary>
    /// <param name="cost">The cost in US dollars.</param>
    /// <returns>Between 0 and the column maximum, four decimals.</returns>
    private static decimal ClampCost(decimal cost) => Math.Min(MaxCost, Math.Max(0m, decimal.Round(cost, 4)));
}
