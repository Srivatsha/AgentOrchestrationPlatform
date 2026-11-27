// File: ConnectionDataModels.cs
// The wire records and ports of a relational connection's DATA tab (build-project-connections-b, D3, slice B3a): the list of data items (tables, views, indexed views and queries of the
// connection's OWNED definition, with the status computed from its Published and Draft versions), the pure query check, the Draft saves (query, add tables, remove) and the read the
// service computes everything from. Nothing here holds a secret, a login or a database row. The JSON shapes are documented on each record; the Console reads exactly these.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Data;

/// <summary>One declared input (@name) of a query as the list shows it.</summary>
/// <param name="Name">The input name without the @.</param>
/// <param name="Type">string, integer, number, boolean, date, date-time or uuid.</param>
/// <param name="Required">Whether a caller must supply it.</param>
/// <param name="Sensitive">True when its value is masked in step details.</param>
public sealed record DataItemInput(string Name, string Type, bool Required, bool Sensitive);

/// <summary>One declared result column of a data item.</summary>
/// <param name="Name">The column name.</param>
/// <param name="Type">The SQL type (lower case).</param>
/// <param name="Sensitive">True when the column is masked.</param>
public sealed record DataItemColumn(string Name, string Type, bool Sensitive);

/// <summary>One data item of the Data tab.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="DisplayName">The name agents and steps see.</param>
/// <param name="Description">What it returns.</param>
/// <param name="Kind">table, view, indexedView, materializedView, tableOrView (a legacy readTable without objectKind) or query.</param>
/// <param name="SchemaObject">schema.name for a table or view, null for a query.</param>
/// <param name="ReadsFrom">Names a query reads, or the one object of a table; null for a caller without connectors.manage or connectors.publish (SE-B14).</param>
/// <param name="Inputs">The declared inputs (empty for a table).</param>
/// <param name="Columns">The declared columns.</param>
/// <param name="Sql">The query text; null for a table and for a caller without connectors.manage or connectors.publish (SE-B14).</param>
/// <param name="Status">approved, draft, waitingForApproval or removedWhenApproved.</param>
public sealed record DataItemView(
    string Key, string DisplayName, string Description, string Kind, string? SchemaObject, IReadOnlyList<string>? ReadsFrom, IReadOnlyList<DataItemInput> Inputs,
    IReadOnlyList<DataItemColumn> Columns, string? Sql, string Status);

/// <summary>The newest submission of the connection (any status).</summary>
/// <param name="SubmissionId">The submission.</param>
/// <param name="Status">Pending, Approved, Superseded or Withdrawn.</param>
public sealed record DataSubmissionView(Guid SubmissionId, string Status);

/// <summary>The answer of GET data-items: <c>{ items, canEdit, owned, submission }</c>.</summary>
/// <param name="Items">The data items.</param>
/// <param name="CanEdit">True when the caller holds connectors.manage and the definition is owned and the connection is not archived.</param>
/// <param name="Owned">True when the connection's definition is the one the connection owns (a legacy definition is read-only here).</param>
/// <param name="Submission">The newest submission, or null.</param>
public sealed record DataItemsView(IReadOnlyList<DataItemView> Items, bool CanEdit, bool Owned, DataSubmissionView? Submission);

/// <summary>A parameter declaration sent by the editor.</summary>
/// <param name="Name">The input name without the @.</param>
/// <param name="Type">string, integer, number, boolean, date, date-time or uuid.</param>
/// <param name="Required">Whether it is required (default false).</param>
/// <param name="MaxLength">Maximum length of a string.</param>
/// <param name="Precision">Precision of a number.</param>
/// <param name="Scale">Scale of a number.</param>
/// <param name="Sensitive">True to mask the value.</param>
public sealed record QueryParameterInput(string? Name, string? Type, bool? Required = null, int? MaxLength = null, int? Precision = null, int? Scale = null, bool? Sensitive = null);

/// <summary>A declared result column sent by the editor (from the test result).</summary>
/// <param name="Name">The column name.</param>
/// <param name="Type">The SQL type (a readable type).</param>
/// <param name="Sensitive">True to mask the column.</param>
public sealed record QueryColumnInput(string? Name, string? Type, bool? Sensitive = null);

/// <summary>The body of POST queries/check.</summary>
/// <param name="Sql">The query text.</param>
/// <param name="Parameters">The declared inputs; null checks with every found @name declared as text.</param>
public sealed record QueryCheckRequest(string? Sql, IReadOnlyList<QueryParameterInput>? Parameters = null);

/// <summary>The answer of POST queries/check: <c>{ accepted, code, position, message, inputsFound, readsFrom }</c>.</summary>
/// <param name="Accepted">True when the query is one read-only statement within the allowed grammar.</param>
/// <param name="Code">The stable refusal code, or null.</param>
/// <param name="Position">The zero-based character position of the first offending token, or null.</param>
/// <param name="Message">Fixed text for the code; never the query.</param>
/// <param name="InputsFound">The @names the query uses (from the lexer, never from string literals).</param>
/// <param name="ReadsFrom">The tables and views an accepted query reads (empty for a refusal).</param>
public sealed record QueryCheckView(bool Accepted, string? Code, int? Position, string? Message, IReadOnlyList<string> InputsFound, IReadOnlyList<string> ReadsFrom);

/// <summary>The body of PUT data-items/queries.</summary>
/// <param name="Key">The key to replace, or null for a new query.</param>
/// <param name="DisplayName">The name agents and steps see.</param>
/// <param name="Description">What it returns.</param>
/// <param name="Sql">The query text (at most 8,000 characters).</param>
/// <param name="Parameters">The declared inputs.</param>
/// <param name="Columns">The declared result columns.</param>
/// <param name="Limit">Optional record limit (1 to 1,000).</param>
/// <param name="TimeoutSeconds">Optional timeout (1 to 30).</param>
public sealed record SaveQueryRequest(
    string? Key, string? DisplayName, string? Description, string? Sql, IReadOnlyList<QueryParameterInput>? Parameters, IReadOnlyList<QueryColumnInput>? Columns, int? Limit = null, int? TimeoutSeconds = null);

/// <summary>The body of POST data-items/tables.</summary>
/// <param name="JobId">A Completed Discover job of this connection.</param>
/// <param name="Keys">The proposal keys the user ticked.</param>
public sealed record AddTablesRequest(Guid? JobId, IReadOnlyList<string>? Keys);

/// <summary>The answer of a data save: <c>{ connectionId, revisionId, definitionVersionId, action, keys, itemCount, saved }</c>.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The Draft revision the save landed on (null when nothing was saved).</param>
/// <param name="DefinitionVersionId">The Draft definition version (null when the definition did not change or nothing was saved).</param>
/// <param name="Action">query-saved, query-replaced, items-added or item-removed.</param>
/// <param name="Keys">The keys the save added or removed (a replaced published query lists the new key first and the removed old key second).</param>
/// <param name="ItemCount">How many data items the saved Draft holds.</param>
/// <param name="Saved">False when nothing changed (every ticked table was already present).</param>
/// <param name="ReplacedKey">The old key a replaced published query was removed under, or null.</param>
public sealed record DataSaveResult(
    Guid ConnectionId, Guid? RevisionId, Guid? DefinitionVersionId, string Action, IReadOnlyList<string> Keys, int ItemCount, bool Saved, string? ReplacedKey = null);

/// <summary>One version of an owned definition as the data service reads it.</summary>
/// <param name="DefinitionVersionId">The version.</param>
/// <param name="VersionNumber">1, 2, ...</param>
/// <param name="Status">Draft, Published, Deprecated or Archived.</param>
/// <param name="EverPublished">True when PublishedAt is set (Published, Deprecated, or Archived after publish).</param>
/// <param name="ManifestJson">The manifest text.</param>
public sealed record DataVersionState(Guid DefinitionVersionId, int VersionNumber, string Status, bool EverPublished, string ManifestJson);

/// <summary>The newest submission as the data service reads it.</summary>
/// <param name="SubmissionId">The submission.</param>
/// <param name="Status">Pending, Approved, Superseded or Withdrawn.</param>
/// <param name="DefinitionVersionId">The definition version it names, or null.</param>
public sealed record DataSubmissionState(Guid SubmissionId, string Status, Guid? DefinitionVersionId);

/// <summary>Everything the data service computes from, read in one tenant-filtered pass.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Archived">True when archived.</param>
/// <param name="DefinitionId">Its definition.</param>
/// <param name="Engine">The definition's engine.</param>
/// <param name="Provider">The definition's provider.</param>
/// <param name="OwnerConnectionId">The connection that owns the definition, or null for a legacy one.</param>
/// <param name="ActiveRevisionId">The connection's Active revision, or null (never approved).</param>
/// <param name="DraftRevisionId">The connection's Draft revision, or null.</param>
/// <param name="ContentRevisionId">The revision whose content a save copies (Draft, else Active), or null.</param>
/// <param name="Content">That revision's content.</param>
/// <param name="Versions">Every version of the definition, oldest first.</param>
/// <param name="LatestSubmission">The newest submission, or null.</param>
public sealed record ConnectionDataState(
    Guid ConnectionId, string Name, string Description, bool Archived, Guid DefinitionId, string Engine, string Provider, Guid? OwnerConnectionId, Guid? ActiveRevisionId, Guid? DraftRevisionId,
    Guid? ContentRevisionId, ConnectionRevisionContent? Content, IReadOnlyList<DataVersionState> Versions, DataSubmissionState? LatestSubmission);

/// <summary>Reads the state the data service works from.</summary>
public interface IConnectionDataStore
{
    /// <summary>Reads the connection, its definition's versions, its revisions' pointers and its newest submission in the caller's tenant.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The state, or null for a foreign or missing connection (one answer).</returns>
    Task<ConnectionDataState?> ReadAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);
}

/// <summary>The data routes' service (connectors.manage writes, agents.view reads).</summary>
public interface IConnectionDataService
{
    /// <summary>Lists the data items with their statuses (agents.view). SQL and reads-from only for connectors.manage or connectors.publish holders.</summary>
    Task<DataItemsView> ListAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Checks a query without touching any database (connectors.manage; 60 per user per minute).</summary>
    Task<QueryCheckView> CheckAsync(Guid connectionId, QueryCheckRequest request, CancellationToken cancellationToken);

    /// <summary>Adds a query to, or replaces one in, the connection's Draft (connectors.manage).</summary>
    Task<DataSaveResult> SaveQueryAsync(Guid connectionId, SaveQueryRequest request, CancellationToken cancellationToken);

    /// <summary>Adds the ticked tables or views of a Completed Discover job to the Draft (connectors.manage).</summary>
    Task<DataSaveResult> AddTablesAsync(Guid connectionId, AddTablesRequest request, CancellationToken cancellationToken);

    /// <summary>Removes one item from the Draft (connectors.manage); the last data item cannot be removed.</summary>
    Task<DataSaveResult> RemoveItemAsync(Guid connectionId, string key, CancellationToken cancellationToken);
}

/// <summary>A per-user sliding-window limit on query checks (60 per minute, in memory: a check reads no data).</summary>
public sealed class QueryCheckRateLimiter
{
    /// <summary>Checks one user may make per window.</summary>
    public const int MaxPerWindow = 60;

    /// <summary>The window length.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid TenantId, Guid UserId), Queue<DateTimeOffset>> _hits = new();
    private readonly TimeProvider _clock;

    /// <summary>Creates the limiter.</summary>
    /// <param name="clock">The clock (tests control it); null uses the system clock.</param>
    public QueryCheckRateLimiter(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>Counts one check for a user and refuses it when the user already made the limit in the window.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.ConnectorRateLimitedException">The user made 60 checks in the last minute (code CHECK_RATE_LIMITED).</exception>
    /// <remarks>Steps: under the user's own lock drop hits older than the window; refuse when the limit is reached (the refused attempt is not counted); otherwise record this hit.</remarks>
    public void Hit(Guid tenantId, Guid userId)
    {
        var now = _clock.GetUtcNow();
        var queue = _hits.GetOrAdd((tenantId, userId), _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() > Window)
            {
                queue.Dequeue();
            }

            if (queue.Count >= MaxPerWindow)
            {
                throw new AgentPlatform.AgentCatalog.Domain.Exceptions.ConnectorRateLimitedException("CHECK_RATE_LIMITED");
            }

            queue.Enqueue(now);
        }
    }
}
