// File: RelationalWizardModels.cs
// The records and persistence PORTS of the relational (SQL Server) side of the connection wizard (build-connection-wizard part B; connection-wizard.md 5.6.4, controls W38 to W40):
//   * the typed connection DETAILS of a revision (server, port, database, encrypt mode, trust flag, read intent, cost guard): no user, password, key or connection string exists in any of
//     these records, by construction (the login is the Broker's, R28). They are part of the revision's content: the revision content hash of the one approval includes them (WA part A
//     deviation 10 is closed here), and they are frozen with the revision by the database trigger.
//   * the relational JOBS the Platform API inserts (ids only, JobKind Test or Introspection) and reads back; the Runner claims and runs them. The Platform API never connects (R40).
//   * the wizard's discover proposal as the UI sees it: items (a table or view each) with a stable operation key, the user ticks them and the wizard generates the owned definition from the choice.
// The records are also JSON bodies of the Gateway routes.

using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>The details a client sends (every member optional so a partial body is a validation error, not a crash). Camel-case JSON: server, port, database, encryptMode, trustServerCertificate, readIntent, costGuardMode, costGuardLimit.</summary>
/// <param name="Server">The host name or IP of the server.</param>
/// <param name="Port">The TCP port (default 1433).</param>
/// <param name="Database">The database name.</param>
/// <param name="EncryptMode">Mandatory (default), Strict or Optional (Development only).</param>
/// <param name="TrustServerCertificate">Skips certificate checks (Development only); default false.</param>
/// <param name="ReadIntent">Asks for a read-only replica; default true.</param>
/// <param name="CostGuardMode">Default (the operator limit), Custom (needs CostGuardLimit 1 to 10,000) or Off; default Default.</param>
/// <param name="CostGuardLimit">The Custom limit, or null.</param>
public sealed record RelationalDetailsInput(
    string? Server, int? Port, string? Database, string? EncryptMode, bool? TrustServerCertificate, bool? ReadIntent, string? CostGuardMode, int? CostGuardLimit);

/// <summary>The details of one revision as stored (normalised, defaults applied).</summary>
/// <param name="Server">The server.</param>
/// <param name="Port">The port.</param>
/// <param name="Database">The database name.</param>
/// <param name="EncryptMode">Optional, Mandatory or Strict.</param>
/// <param name="TrustServerCertificate">The trust flag.</param>
/// <param name="ReadIntent">The read intent flag.</param>
/// <param name="CostGuardMode">Default, Custom or Off.</param>
/// <param name="CostGuardLimit">The Custom limit, or null.</param>
public sealed record RelationalDetailsRecord(
    string Server, int Port, string Database, string EncryptMode, bool TrustServerCertificate, bool ReadIntent, string CostGuardMode, int? CostGuardLimit);

/// <summary>The credential pointer and state of a revision (what the wizard needs to word a refused login: no secret).</summary>
/// <param name="Status">The revision status (Draft, Active, ...).</param>
/// <param name="TargetType">The credential target type, or null.</param>
/// <param name="ScopeName">The credential scope name, or null.</param>
public sealed record RelationalRevisionPointer(string Status, string? TargetType, string? ScopeName);

/// <summary>Reads and writes the details of a connection's revisions in the platform database.</summary>
public interface IRelationalDetailsStore
{
    /// <summary>Reads the status and credential pointer of a revision in the caller's tenant (used to word a refused login).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pointer, or null for a foreign, missing or archived connection or revision.</returns>
    Task<RelationalRevisionPointer?> ReadPointerAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Reads the details of a revision in the caller's tenant (any status; the caller decides who may read).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The details, or null when the connection or revision is foreign, missing or has none (one answer).</returns>
    Task<RelationalDetailsRecord?> ReadAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Writes the details of the connection's Draft revision in one transaction (connection lock, then the revision, then the details row), recording the caller as a contributor.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="details">The validated details.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The Draft revision id the details were written to.</returns>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogNotFoundException">The connection is foreign or missing.</exception>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogConflictException">The connection is archived, is not a relational connection, or has no Draft revision.</exception>
    Task<Guid> WriteDraftAsync(Guid tenantId, Guid userId, Guid connectionId, RelationalDetailsRecord details, CancellationToken cancellationToken);
}

/// <summary>One table or view the introspection proposes, as the Discover step shows it (a tick box each).</summary>
/// <param name="Key">The operation key a tick generates (read_orders); unique within the proposal.</param>
/// <param name="DisplayName">The display name from the proposal.</param>
/// <param name="Schema">The schema name (sanitised by the engine; metadata only).</param>
/// <param name="Object">The table or view name.</param>
/// <param name="ColumnCount">How many readable columns the operation declares.</param>
/// <param name="Description">A fixed engine-written sentence (never database text).</param>
/// <param name="ObjectKind">table, view, indexedView or materializedView from the proposal operation (so the Add tables dialog can label each row); null when the proposal carries none or any other text (allow-listed, never free text).</param>
public sealed record RelationalProposedItem(string Key, string DisplayName, string Schema, string Object, int ColumnCount, string Description, string? ObjectKind = null);

/// <summary>A relational job as the wizard shows it.</summary>
/// <param name="JobId">The job.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision tested or introspected.</param>
/// <param name="Kind">Test or Introspection.</param>
/// <param name="Status">Pending, Running, Completed, Failed or Expired.</param>
/// <param name="OutcomeCode">OK or the stable code (never a message), once finished.</param>
/// <param name="Message">Fixed plain-language text for the code, once finished.</param>
/// <param name="WarningCodes">Write-right warning codes of a finished Test (empty otherwise).</param>
/// <param name="ElapsedMs">The Test's elapsed milliseconds.</param>
/// <param name="ObjectCount">Objects proposed by a finished introspection.</param>
/// <param name="ColumnCount">Columns proposed.</param>
/// <param name="Truncated">True when a bound cut the proposal.</param>
/// <param name="Items">The proposed tables and views of a completed introspection; null otherwise.</param>
/// <param name="HostDecision">Non-secret advisory for the Console to word LOGIN_REFUSED precisely, set only on a finished job whose outcome is LOGIN_REFUSED: Listed (the login is bound to this connection's server, so the refusal is
/// something else: the login, the vault or the Broker), NotListed (the destination binding rule refused: the revision was not submitted for approval, or the login is already approved for a different destination) or Unknown (the decision could
/// not be read). It is computed at read time from the same binding rule the Runner and the Broker use; it is advice, not the decision (the Broker decides). NoAllowedHosts is retired.</param>
public sealed record RelationalJobView(
    Guid JobId, Guid ConnectionId, Guid RevisionId, string Kind, string Status, string? OutcomeCode, string? Message, IReadOnlyList<string> WarningCodes, long? ElapsedMs,
    int? ObjectCount, int? ColumnCount, bool? Truncated, IReadOnlyList<RelationalProposedItem>? Items, string? HostDecision = null);

/// <summary>A job row as the store returns it (the proposal text stays inside the service).</summary>
/// <param name="JobId">The job.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision.</param>
/// <param name="Kind">Test or Introspection.</param>
/// <param name="Status">The status.</param>
/// <param name="RequestedBy">The requester.</param>
/// <param name="OutcomeCode">The outcome code, or null while open.</param>
/// <param name="WarningCodes">The comma list of warning codes, or null.</param>
/// <param name="ElapsedMs">The elapsed milliseconds of a Test, or null.</param>
/// <param name="ObjectCount">Objects proposed, or null.</param>
/// <param name="ColumnCount">Columns proposed, or null.</param>
/// <param name="Truncated">True when cut, or null.</param>
/// <param name="ProposalJson">The proposal manifest text of a completed introspection, or null.</param>
public sealed record RelationalJobRow(
    Guid JobId, Guid ConnectionId, Guid RevisionId, string Kind, string Status, Guid RequestedBy, string? OutcomeCode, string? WarningCodes, long? ElapsedMs,
    int? ObjectCount, int? ColumnCount, bool? Truncated, string? ProposalJson);

/// <summary>Inserts and reads the relational job rows (the Platform API never connects: the Runner claims them).</summary>
public interface IRelationalJobStore
{
    /// <summary>Inserts a Pending job for the connection's Draft or Active revision (ids only) under the connection lock and the tenant rate limit.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The requester.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision, or null for the connection's Draft (else Active) revision.</param>
    /// <param name="kind">Test or Introspection.</param>
    /// <param name="jobId">A pre-generated job id (so the audit record can name it before the row exists).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job as inserted.</returns>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogNotFoundException">The connection or revision is foreign or missing.</exception>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogConflictException">The connection is archived, is not relational, has no usable revision or no details, or has an open job.</exception>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.ConnectorRateLimitedException">A per-user or per-tenant limit was hit.</exception>
    Task<RelationalJobRow> InsertAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, string kind, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Reads a job of the caller's tenant and connection.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="connectionId">The connection the route names.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The row, or null when the job is foreign, missing or belongs to another connection (one answer).</returns>
    Task<RelationalJobRow?> ReadAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken);
}

/// <summary>The wizard's relational Test and Discover requests (ids only; the Runner does the work).</summary>
public interface IRelationalWizardService
{
    /// <summary>Reads the details of a revision (agents.view); foreign and missing are the same 404.</summary>
    Task<RelationalDetailsRecord> GetDetailsAsync(Guid connectionId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Saves the details of the connection's Draft revision (connectors.manage): target policy check, secret scan, no user or password field exists.</summary>
    Task<RelationalDetailsRecord> PutDraftDetailsAsync(Guid connectionId, RelationalDetailsInput input, CancellationToken cancellationToken);

    /// <summary>Requests a relational Test or Discover job (connectors.manage); the Runner claims it. Writes the audit record before the row exists.</summary>
    Task<RelationalJobView> RequestJobAsync(Guid connectionId, string kind, CancellationToken cancellationToken);

    /// <summary>Reads a job (agents.view) with the Discover items of a completed introspection.</summary>
    Task<RelationalJobView> GetJobAsync(Guid connectionId, Guid jobId, CancellationToken cancellationToken);
}

/// <summary>The audit port of the relational wizard's Platform API events (connectors.discovery.requested, kind Test or Introspection; ids only).</summary>
public interface IRelationalWizardAudit
{
    /// <summary>Records one job request or its refusal. Never a server, database, login, SQL or address.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="jobId">The job id (pre-generated).</param>
    /// <param name="kind">Test or Introspection.</param>
    /// <param name="refusalCode">null when accepted, else the fixed refusal code.</param>
    /// <param name="required">True for the Granted record (a failed write stops the request).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RecordJobRequestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid jobId, string kind, string? refusalCode, bool required, CancellationToken cancellationToken);
}

/// <summary>What a Discover tick selects: the finished introspection job and the operation keys the user ticked.</summary>
/// <param name="JobId">A Completed introspection job of THIS connection.</param>
/// <param name="Keys">The operation keys to generate (at least one).</param>
public sealed record RelationalDiscoverySelection(Guid JobId, IReadOnlyList<string> Keys);

/// <summary>Reads and filters the proposal manifest of a completed introspection job.</summary>
public static class RelationalProposal
{
    /// <summary>Lists the tick-box items of a proposal manifest.</summary>
    /// <param name="proposalJson">The proposal manifest text (the Runner wrote it; it is metadata only).</param>
    /// <returns>One item per readTable operation; an unreadable proposal yields none.</returns>
    /// <remarks>Steps: parse the JSON; for every operation of kind readTable read key, displayName, object schema and name, the column count and the description; skip anything shaped otherwise.</remarks>
    public static IReadOnlyList<RelationalProposedItem> Items(string proposalJson)
    {
        var items = new List<RelationalProposedItem>();
        try
        {
            using var document = JsonDocument.Parse(proposalJson);
            if (!document.RootElement.TryGetProperty("operations", out var operations) || operations.ValueKind != JsonValueKind.Array)
            {
                return items;
            }

            foreach (var operation in operations.EnumerateArray())
            {
                if (operation.ValueKind != JsonValueKind.Object || Text(operation, "kind") != "readTable" || !operation.TryGetProperty("object", out var obj) || obj.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var columns = operation.TryGetProperty("columns", out var c) && c.ValueKind == JsonValueKind.Array ? c.GetArrayLength() : 0;
                items.Add(new RelationalProposedItem(Text(operation, "key") ?? string.Empty, Text(operation, "displayName") ?? string.Empty, Text(obj, "schema") ?? string.Empty, Text(obj, "name") ?? string.Empty, columns, Text(operation, "description") ?? string.Empty, KindOf(Text(operation, "objectKind"))));
            }
        }
        catch (JsonException)
        {
            return Array.Empty<RelationalProposedItem>();
        }

        return items;
    }

    /// <summary>Allow-lists an objectKind text.</summary>
    /// <param name="kind">The proposal operation's objectKind, or null.</param>
    /// <returns>table, view, indexedView or materializedView; null for anything else.</returns>
    private static string? KindOf(string? kind) => kind is "table" or "view" or "indexedView" or "materializedView" ? kind : null;

    /// <summary>Reads a string property, or null.</summary>
    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
