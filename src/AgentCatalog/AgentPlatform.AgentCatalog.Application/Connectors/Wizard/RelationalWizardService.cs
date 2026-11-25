// File: RelationalWizardService.cs
// The Platform API's relational (SQL Server) wizard logic (build-connection-wizard part B; connection-wizard.md 5.6.2 and 5.6.4; controls W38 to W40):
//   * RelationalDetailsChecker: the pure rules of a relational connection's DETAILS: server, port, database, encrypt mode, trust flag, read intent and cost guard, checked with the engine's own
//     DatabaseTargetPolicy.CheckDetails (shape, TLS, operator server and port lists, platform endpoints by text: fast feedback, the Runner decides again at connect time), a secret scan
//     (C9), and the cost-guard shape (Custom needs 1 to 10,000, nothing else carries a limit). There is no user, password, key or connection-string field anywhere (R28).
//   * RelationalWizardService: the connection-details routes (GET a revision's, PUT the Draft's: connectors.manage, policy-checked, foreign ids the same 404) and the Test and Discover job
//     requests. A job is a row with ids only (JobKind Test or Introspection); the RUNNER claims and runs it. The Platform API never connects, never calls the engine and never receives a
//     login. Every request writes connectors.discovery.requested (kind Test or Introspection) BEFORE the row exists: a failed audit write inserts nothing.
//   * Job results are read back here: a finished Test shows its code, plain-language text, warning codes and elapsed time; a completed Introspection shows the tick-box items of its proposal.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>The pure rules of a relational connection's details.</summary>
public sealed class RelationalDetailsChecker
{
    private readonly DatabaseTargetPolicy _policy;

    /// <summary>Creates the checker.</summary>
    /// <param name="policy">The engine's target policy built from the operator's RelationalEngine settings and the environment.</param>
    public RelationalDetailsChecker(DatabaseTargetPolicy policy) => _policy = policy;

    /// <summary>Normalises a client's input (defaults applied) and lists the problems.</summary>
    /// <param name="input">The input.</param>
    /// <returns>The normalised record (null when a required member is missing or invalid) and the problems (empty when valid).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Required members: server, port (default 1433), database; encrypt mode (default Mandatory), trust flag (default false), read intent (default true), cost guard (default Default).
    /// 2. Secret scan of the text members (C9): a value that looks like a secret is refused.
    /// 3. Cost-guard shape: Custom needs a limit of 1 to 10,000; any other mode carries none.
    /// 4. The engine's target policy on the details (SERVER_NOT_ALLOWED, TLS_NOT_ALLOWED); the code is the problem code and no value is echoed.
    /// </remarks>
    public (RelationalDetailsRecord? Details, List<ValidationDetail> Problems) Check(RelationalDetailsInput? input)
    {
        var problems = new List<ValidationDetail>();
        if (input is null)
        {
            problems.Add(new ValidationDetail("DETAILS_REQUIRED", "$.relational", "The connection details are required."));
            return (null, problems);
        }

        var server = input.Server?.Trim();
        var database = input.Database?.Trim();
        var port = input.Port ?? 1433;
        var encrypt = string.IsNullOrWhiteSpace(input.EncryptMode) ? "Mandatory" : input.EncryptMode.Trim();
        var guard = string.IsNullOrWhiteSpace(input.CostGuardMode) ? "Default" : input.CostGuardMode.Trim();
        if (string.IsNullOrEmpty(server) || server.Length > 253)
        {
            problems.Add(new ValidationDetail("SERVER_INVALID", "$.relational.server", "The server must be 1 to 253 characters."));
        }

        if (string.IsNullOrEmpty(database) || database.Length > 128)
        {
            problems.Add(new ValidationDetail("DATABASE_INVALID", "$.relational.database", "The database name must be 1 to 128 characters."));
        }

        if (port is < 1 or > 65535)
        {
            problems.Add(new ValidationDetail("PORT_INVALID", "$.relational.port", "The port must be from 1 to 65535."));
        }

        if (!Enum.TryParse<EncryptMode>(encrypt, ignoreCase: false, out var encryptMode) || !Enum.IsDefined(encryptMode))
        {
            problems.Add(new ValidationDetail("ENCRYPT_MODE_INVALID", "$.relational.encryptMode", "The encryption mode must be Mandatory, Strict or Optional."));
        }

        if (!Enum.TryParse<CostGuardMode>(guard, ignoreCase: false, out var guardMode) || !Enum.IsDefined(guardMode))
        {
            problems.Add(new ValidationDetail("COST_GUARD_INVALID", "$.relational.costGuardMode", "The cost guard must be Default, Custom or Off."));
        }
        else if (guardMode == CostGuardMode.Custom ? input.CostGuardLimit is not (>= 1 and <= RelationalLimits.MaxQueryCostLimit) : input.CostGuardLimit is not null)
        {
            problems.Add(new ValidationDetail("COST_GUARD_LIMIT_INVALID", "$.relational.costGuardLimit", "Custom needs a limit from 1 to 10,000; Default and Off carry none."));
        }

        var probe = JsonSerializer.Serialize(new { server, database, encryptMode = encrypt, costGuardMode = guard });
        foreach (var path in SecretLikeContent.FindPaths(probe))
        {
            problems.Add(new ValidationDetail("LITERAL_SECRET", "$.relational" + path[1..], "A value looks like a secret; connection details never hold secrets."));
        }

        if (problems.Count > 0)
        {
            return (null, problems);
        }

        var record = new RelationalDetailsRecord(
            server!, port, database!, encrypt, input.TrustServerCertificate ?? false, input.ReadIntent ?? true, guard, guardMode == CostGuardMode.Custom ? input.CostGuardLimit : null);
        problems.AddRange(CheckRecord(record));
        return (problems.Count == 0 ? record : null, problems);
    }

    /// <summary>Applies the engine's target policy to stored details (used when a revision is submitted and approved).</summary>
    /// <param name="record">The details.</param>
    /// <returns>The problems (the policy's stable code, a masked path); empty when the policy accepts them.</returns>
    public List<ValidationDetail> CheckRecord(RelationalDetailsRecord record)
    {
        var problems = new List<ValidationDetail>();
        var encrypt = Enum.TryParse<EncryptMode>(record.EncryptMode, false, out var e) ? e : (EncryptMode)(-1);
        var guard = Enum.TryParse<CostGuardMode>(record.CostGuardMode, false, out var g) ? g : (CostGuardMode)(-1);
        var code = _policy.CheckDetails(new ConnectionDetails(record.Server, record.Port, record.Database, encrypt, record.TrustServerCertificate, record.ReadIntent, guard, record.CostGuardLimit));
        if (code is not null)
        {
            problems.Add(new ValidationDetail(code, "$.relational", RelationalErrorCodes.MessageFor(code)));
        }

        return problems;
    }
}

/// <summary>Implements <see cref="IRelationalWizardService"/>.</summary>
public sealed class RelationalWizardService : IRelationalWizardService
{
    private readonly IRelationalDetailsStore _details;
    private readonly IRelationalJobStore _jobs;
    private readonly RelationalDetailsChecker _checker;
    private readonly CatalogCallerGuard _guard;
    private readonly IRelationalWizardAudit? _audit;
    private readonly ICredentialHostPolicy? _hostPolicy;
    private readonly ILogger<RelationalWizardService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="details">Reads and writes the details of revisions.</param>
    /// <param name="jobs">Inserts and reads the job rows.</param>
    /// <param name="checker">The details rules.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Log (ids only, C17).</param>
    /// <param name="audit">Writes the platform audit records of job requests; null (a host without the platform audit) refuses job requests (fail closed).</param>
    /// <param name="hostPolicy">The destination binding rule, used only to word a refused login (the job view's HostDecision); null leaves HostDecision unset.</param>
    public RelationalWizardService(IRelationalDetailsStore details, IRelationalJobStore jobs, RelationalDetailsChecker checker, CatalogCallerGuard guard, ILogger<RelationalWizardService> logger, IRelationalWizardAudit? audit = null, ICredentialHostPolicy? hostPolicy = null)
    {
        _hostPolicy = hostPolicy;
        _details = details;
        _jobs = jobs;
        _checker = checker;
        _guard = guard;
        _logger = logger;
        _audit = audit;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: agents.view; read by tenant, connection and revision; no row (foreign, missing, no details) is the one 404.</remarks>
    public async Task<RelationalDetailsRecord> GetDetailsAsync(Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return await _details.ReadAsync(tenantId, connectionId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; tenant and user from the caller.
    /// 2. Normalise and check the details (400 CONNECTION_INVALID with stable codes and masked paths).
    /// 3. The store writes the details of the connection's Draft revision under the connection lock and records the caller as a contributor (a save is a contributor save: a later approval cannot be by this person).
    /// </remarks>
    public async Task<RelationalDetailsRecord> PutDraftDetailsAsync(Guid connectionId, RelationalDetailsInput input, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var (record, problems) = _checker.Check(input);
        if (record is null)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", problems);
        }

        var revisionId = await _details.WriteDraftAsync(tenantId, userId, connectionId, record, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Relational wizard: details of connection {ConnectionId} (revision {RevisionId}) saved by {UserId} in tenant {TenantId}.", connectionId, revisionId, userId, tenantId);
        return record;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; the kind must be test or introspection (400 JOB_KIND_INVALID).
    /// 2. No audit sink is a refusal (the request must be recorded before the row exists).
    /// 3. Write the REQUIRED Granted record under a pre-generated job id, then insert the Pending row (ids only) under the connection lock: one open job per connection (409), per-user and per-tenant limits (429).
    ///    A store refusal after the Granted record is followed by a Denied record with its code.
    /// </remarks>
    public async Task<RelationalJobView> RequestJobAsync(Guid connectionId, string kind, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var jobKind = (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "test" => RelationalJobKinds.Test,
            "introspection" or "discover" => RelationalJobKinds.Introspection,
            _ => throw new AgentCatalogValidationException("JOB_KIND_INVALID", "The job kind must be test or discover."),
        };
        if (_audit is null)
        {
            _logger.LogError("Relational wizard: no audit sink is configured; the {Kind} job request for connection {ConnectionId} is refused.", jobKind, connectionId);
            throw new AgentCatalogConflictException("AUDIT_UNAVAILABLE", "This request cannot be recorded right now, so it was not accepted.");
        }

        var jobId = Guid.NewGuid();
        await _audit.RecordJobRequestAsync(tenantId, userId, connectionId, jobId, jobKind, null, required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            var row = await _jobs.InsertAsync(tenantId, userId, connectionId, null, jobKind, jobId, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Relational wizard: {Kind} job {JobId} requested for connection {ConnectionId} by {UserId} in tenant {TenantId}.", jobKind, jobId, connectionId, userId, tenantId);
            return ToView(row);
        }
        catch (Exception ex) when (ex is AgentCatalogNotFoundException or AgentCatalogConflictException or ConnectorRateLimitedException)
        {
            var code = ex switch
            {
                AgentCatalogNotFoundException => "NOT_FOUND",
                ConnectorRateLimitedException limited => limited.Code ?? "RATE_LIMITED",
                _ => "CONFLICT",
            };
            await _audit.RecordJobRequestAsync(tenantId, userId, connectionId, jobId, jobKind, code, required: false, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: agents.view; read the job by tenant, connection and job id (foreign, missing and another connection's job are the one 404); map it to the view with the Discover items of a completed introspection;
    /// for a finished job whose outcome is LOGIN_REFUSED also word the refusal (HostDecision, see <see cref="HostDecisionAsync"/>).
    /// </remarks>
    public async Task<RelationalJobView> GetJobAsync(Guid connectionId, Guid jobId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var row = await _jobs.ReadAsync(tenantId, connectionId, jobId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var view = ToView(row);
        return row.Status is "Completed" or "Failed" && string.Equals(row.OutcomeCode, RelationalErrorCodes.LoginRefused, StringComparison.Ordinal)
            ? view with { HostDecision = await HostDecisionAsync(tenantId, row, cancellationToken).ConfigureAwait(false) }
            : view;
    }

    /// <summary>Words a refused login: asks the destination binding rule about the job's own revision and server (the same question the Runner and the Broker answer).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="row">The finished job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Listed (the login is bound to this server), NotListed (the rule refused: not submitted, or bound elsewhere) or Unknown.</returns>
    /// <remarks>Steps: read the revision pointer (status, scope) and the details (server, port) in the caller's tenant; normalise the server; ask the policy with the job kind's purpose; map Allow to Listed, a binding refusal (NotSubmitted, DestinationMismatch, ScopeBoundElsewhere) to NotListed, anything unreadable to Unknown. No value is logged.</remarks>
    private async Task<string> HostDecisionAsync(Guid tenantId, RelationalJobRow row, CancellationToken cancellationToken)
    {
        if (_hostPolicy is null)
        {
            return "Unknown";
        }

        try
        {
            var pointer = await _details.ReadPointerAsync(tenantId, row.ConnectionId, row.RevisionId, cancellationToken).ConfigureAwait(false);
            var details = await _details.ReadAsync(tenantId, row.ConnectionId, row.RevisionId, cancellationToken).ConfigureAwait(false);
            var host = details is null ? null : CredentialHostNormalizer.FromServer(details.Server, details.Port).Value;
            if (pointer?.ScopeName is null || host is null || !string.Equals(pointer.TargetType, CredentialHostNormalizer.RelationalTargetType, StringComparison.Ordinal))
            {
                return "Unknown";
            }

            var decision = await _hostPolicy.EvaluateAsync(
                new CredentialHostQuery(
                    tenantId, CredentialHostNormalizer.RelationalTargetType, pointer.ScopeName, host,
                    string.Equals(pointer.Status, "Active", StringComparison.Ordinal) ? CredentialRevisionState.Active : CredentialRevisionState.Draft,
                    row.Kind == RelationalJobKinds.Introspection ? CredentialHostPurpose.Introspection : CredentialHostPurpose.ConnectionTest, row.RevisionId),
                cancellationToken).ConfigureAwait(false);
            return decision.MayDeliver ? "Listed"
                : decision.Refusal is CredentialHostRefusal.NotSubmitted or CredentialHostRefusal.DestinationMismatch or CredentialHostRefusal.ScopeBoundElsewhere ? "NotListed"
                : "Unknown";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Relational wizard: the host decision of job {JobId} could not be worded ({FailureType}).", row.JobId, ex.GetType().Name);
            return "Unknown";
        }
    }

    /// <summary>Maps a job row to the view the wizard shows (plain-language text for the code; items of a completed proposal).</summary>
    /// <param name="row">The row.</param>
    /// <returns>The view.</returns>
    public static RelationalJobView ToView(RelationalJobRow row)
    {
        var warnings = string.IsNullOrEmpty(row.WarningCodes) ? Array.Empty<string>() : row.WarningCodes.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var finished = row.Status is "Completed" or "Failed";
        var message = finished
            ? string.Equals(row.OutcomeCode, "OK", StringComparison.Ordinal) ? "It worked." : row.OutcomeCode is { } code ? RelationalErrorCodes.MessageFor(code) : null
            : row.Status == "Expired" ? "No Runner finished this in time; try again." : null;
        var items = row.Kind == RelationalJobKinds.Introspection && row.Status == "Completed" && row.ProposalJson is { } proposal ? RelationalProposal.Items(proposal) : null;
        return new RelationalJobView(row.JobId, row.ConnectionId, row.RevisionId, row.Kind, row.Status, row.OutcomeCode, message, warnings, row.ElapsedMs, row.ObjectCount, row.ColumnCount, row.Truncated, items);
    }
}
