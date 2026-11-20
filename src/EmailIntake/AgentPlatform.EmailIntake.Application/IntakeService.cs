// File: IntakeService.cs
// The Platform API's intake logic (threat model 5.6, controls EI-C04, EI-C15, EI-C37, EI-C38, EI-C39, EI-C42, EI-C43): create, list, get, update, delete, start, stop and
// the recent-messages view of a project's intakes, plus the mailbox connection's details and its Test/Discover job requests. No business logic lives in the controller.
//   * Identity and tenant come only from IIntakeCallerContext (the validated principal); the route's project must pass IProjectAccessPolicy; an unreachable project, an
//     intake of another project or tenant, and a missing intake are the SAME IntakeNotFoundException (404).
//   * intake.manage is the route policy (Admin only, Q3); the creator must ALSO hold queues.manage (queue target) or runs.start (workflow target); re-checked at start.
//   * The target queue or workflow must be in the SAME tenant and the intake's project; a tenant-shared queue (no project) is refused (EI-C38).
//   * Start requires the connection's ACTIVE (second-person approved) Mailbox revision (EI-C04).
//   * Every action writes its audit record (Granted) BEFORE the change; a refusal writes Denied with the code. A failed required write changes nothing.
//   * The Platform API never connects to a mail server: Test and Discover are job rows with ids only (EI-C03).

using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>The validated caller of an intake route.</summary>
public interface IIntakeCallerContext
{
    /// <summary>The tenant (from the validated principal).</summary>
    Guid TenantId { get; }

    /// <summary>The user (from the validated principal).</summary>
    Guid UserId { get; }

    /// <summary>True when the caller may reach the project (member or tenant Admin, IProjectAccessPolicy).</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when reachable.</returns>
    Task<bool> CanAccessProjectAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>True when the caller's personas grant the permission.</summary>
    /// <param name="permissionCode">The code (queues.manage, runs.start).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when granted.</returns>
    Task<bool> HasPermissionAsync(string permissionCode, CancellationToken cancellationToken);
}

/// <summary>A request to create or update an intake.</summary>
/// <param name="Name">The name (1 to 200 characters, unique in the tenant).</param>
/// <param name="ConnectionId">The mailbox connection.</param>
/// <param name="Folder">The folder to watch.</param>
/// <param name="ProcessedAction">Keyword or Move.</param>
/// <param name="MoveFolder">The move folder (Move only).</param>
/// <param name="FromFilter">An address or @domain, or null.</param>
/// <param name="SubjectContains">Subject text, or null.</param>
/// <param name="HasAttachment">Only messages with an attachment.</param>
/// <param name="PollIntervalSeconds">Poll interval (default 120, at least 60).</param>
/// <param name="MaxMessagesPerCycle">Messages per cycle (default 50, 1 to 50).</param>
/// <param name="AllowedKinds">Attachment kinds (pdf, png, jpeg, tiff, csv, xlsx), or null for all six.</param>
/// <param name="TargetKind">Queue or Workflow.</param>
/// <param name="TargetQueueId">The queue (Queue target).</param>
/// <param name="TargetWorkflowId">The workflow (Workflow target).</param>
public sealed record IntakeWriteRequest(
    string? Name, Guid? ConnectionId, string? Folder, string? ProcessedAction, string? MoveFolder, string? FromFilter, string? SubjectContains, bool? HasAttachment,
    int? PollIntervalSeconds, int? MaxMessagesPerCycle, IReadOnlyList<string>? AllowedKinds, string? TargetKind, Guid? TargetQueueId, Guid? TargetWorkflowId);

/// <summary>The last cycle of an intake.</summary>
/// <param name="StartedAt">When it started.</param>
/// <param name="CompletedAt">When it completed, or null while running.</param>
/// <param name="ResultCode">OK or a code, or null while running.</param>
/// <param name="Listed">Messages listed.</param>
/// <param name="Stored">Messages stored.</param>
/// <param name="Refused">Messages refused.</param>
/// <param name="Skipped">Messages skipped.</param>
public sealed record IntakeCycleView(DateTime StartedAt, DateTime? CompletedAt, string? ResultCode, int Listed, int Stored, int Refused, int Skipped);

/// <summary>An intake as the API returns it.</summary>
/// <param name="IntakeId">The intake.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="Name">The name.</param>
/// <param name="ConnectionId">The mailbox connection.</param>
/// <param name="Status">Stopped, Running or Paused.</param>
/// <param name="PausedReason">The reason code when Paused.</param>
/// <param name="Folder">The folder.</param>
/// <param name="ProcessedAction">Keyword or Move.</param>
/// <param name="MoveFolder">The move folder.</param>
/// <param name="FromFilter">The from filter.</param>
/// <param name="SubjectContains">The subject filter.</param>
/// <param name="HasAttachment">The attachment filter.</param>
/// <param name="PollIntervalSeconds">The poll interval.</param>
/// <param name="MaxMessagesPerCycle">Messages per cycle.</param>
/// <param name="AllowedKinds">The allowed attachment kinds.</param>
/// <param name="TargetKind">Queue or Workflow.</param>
/// <param name="TargetId">The queue or workflow.</param>
/// <param name="CreatedAt">Created.</param>
/// <param name="UpdatedAt">Updated.</param>
/// <param name="LastCycle">The last cycle, or null.</param>
public sealed record IntakeView(
    Guid IntakeId, Guid ProjectId, string Name, Guid ConnectionId, string Status, string? PausedReason, string Folder, string ProcessedAction, string? MoveFolder,
    string? FromFilter, string? SubjectContains, bool HasAttachment, int PollIntervalSeconds, int MaxMessagesPerCycle, IReadOnlyList<string> AllowedKinds,
    string TargetKind, Guid TargetId, DateTime CreatedAt, DateTime UpdatedAt, IntakeCycleView? LastCycle);

/// <summary>One message as the recent-messages view lists it: states, codes and counts only (no address, subject, body or filename).</summary>
/// <param name="MessageId">The message row.</param>
/// <param name="State">Claimed, Stored, Delivered, Refused, Skipped or Failed.</param>
/// <param name="ReasonCode">The reason code, or null.</param>
/// <param name="SenderDomain">The sender domain (A-label), or null.</param>
/// <param name="ReceivedAt">The server's receive time, or null.</param>
/// <param name="CreatedAt">When intake first saw it.</param>
/// <param name="SizeBytes">The raw size.</param>
/// <param name="AttachmentsAccepted">Stored attachments.</param>
/// <param name="AttachmentsRefused">Refused attachments.</param>
/// <param name="QueueItemId">The queue item, or null.</param>
/// <param name="RunId">The run, or null.</param>
public sealed record IntakeMessageView(
    Guid MessageId, string State, string? ReasonCode, string? SenderDomain, DateTime? ReceivedAt, DateTime CreatedAt, long SizeBytes, int AttachmentsAccepted, int AttachmentsRefused,
    Guid? QueueItemId, Guid? RunId);

/// <summary>The mailbox details of a connection revision (no secret field exists: the user name is vault material).</summary>
/// <param name="Protocol">imap or graph.</param>
/// <param name="Server">The IMAP server.</param>
/// <param name="Port">The port (993 default; 443 for Graph).</param>
/// <param name="Security">implicitTls or startTls (IMAP).</param>
/// <param name="MailboxAddress">The Graph mailbox.</param>
public sealed record MailboxDetails(string? Protocol, string? Server, int? Port, string? Security, string? MailboxAddress);

/// <summary>A mailbox Test or Discover job as the API returns it.</summary>
/// <param name="JobId">The job.</param>
/// <param name="Kind">Test or Discover.</param>
/// <param name="Status">Pending, Running, Completed or Expired.</param>
/// <param name="ResultCode">OK or a code, or null.</param>
/// <param name="KeywordsSupported">Test: the server accepts custom keywords.</param>
/// <param name="MoveSupported">Test: the server supports MOVE.</param>
/// <param name="Folders">Discover: folder names.</param>
public sealed record MailboxJobView(Guid JobId, string Kind, string Status, string? ResultCode, bool? KeywordsSupported, bool? MoveSupported, IReadOnlyList<string>? Folders);

/// <summary>A row of the intake table for the service.</summary>
/// <param name="IntakeId">The intake.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="Status">The status.</param>
/// <param name="TargetKind">Queue or Workflow.</param>
/// <param name="ConnectionId">The connection.</param>
public sealed record IntakeKey(Guid IntakeId, Guid TenantId, Guid ProjectId, string Status, string TargetKind, Guid ConnectionId);

/// <summary>The intake row to insert or update.</summary>
/// <param name="IntakeId">The intake.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="Name">The name.</param>
/// <param name="Settings">The settings.</param>
/// <param name="AllowedKinds">The allow-list text, or null.</param>
/// <param name="TargetKind">Queue or Workflow.</param>
/// <param name="TargetQueueId">The queue.</param>
/// <param name="TargetWorkflowId">The workflow.</param>
/// <param name="UserId">The acting user.</param>
public sealed record IntakeRow(
    Guid IntakeId, Guid TenantId, Guid ProjectId, Guid ConnectionId, string Name, IntakeSettings Settings, string? AllowedKinds, string TargetKind, Guid? TargetQueueId, Guid? TargetWorkflowId, Guid UserId);

/// <summary>The Platform API's intake store.</summary>
public interface IIntakeApiStore
{
    /// <summary>True when the connection exists in the tenant, is not archived and has mailbox details on some revision.</summary>
    Task<bool> IsMailboxConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>True when the connection has an ACTIVE Mailbox revision with details (EI-C04).</summary>
    Task<bool> HasActiveMailboxRevisionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>The project of a queue of the tenant (null project for a shared queue), or false when the queue does not exist.</summary>
    Task<(bool Exists, Guid? ProjectId)> FindQueueProjectAsync(Guid tenantId, Guid queueId, CancellationToken cancellationToken);

    /// <summary>The project of a (not deleted) workflow of the tenant, or false when it does not exist.</summary>
    Task<(bool Exists, Guid? ProjectId)> FindWorkflowProjectAsync(Guid tenantId, Guid workflowId, CancellationToken cancellationToken);

    /// <summary>Inserts an intake (Stopped). Throws IntakeConflictException on a duplicate name.</summary>
    Task InsertAsync(IntakeRow row, CancellationToken cancellationToken);

    /// <summary>Updates an intake that is not Running. Returns false when it no longer qualifies.</summary>
    Task<bool> UpdateAsync(IntakeRow row, CancellationToken cancellationToken);

    /// <summary>Deletes a non-running intake that has no messages. Returns false when it has messages or is Running.</summary>
    Task<bool> DeleteAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken);

    /// <summary>Sets the status (Running clears PausedReason).</summary>
    Task<bool> SetStatusAsync(Guid tenantId, Guid intakeId, string status, CancellationToken cancellationToken);

    /// <summary>Reads the key facts of an intake of the tenant.</summary>
    Task<IntakeKey?> FindKeyAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken);

    /// <summary>Reads one intake view.</summary>
    Task<IntakeView?> GetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken);

    /// <summary>Lists a project's intakes.</summary>
    Task<IReadOnlyList<IntakeView>> ListAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Lists recent messages (newest first).</summary>
    Task<IReadOnlyList<IntakeMessageView>> ListMessagesAsync(Guid tenantId, Guid intakeId, string? state, int take, CancellationToken cancellationToken);

    /// <summary>Reads a revision's mailbox details, or null.</summary>
    Task<MailboxDetails?> GetDetailsAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Upserts the Draft revision's details; returns false when the connection has no Draft revision.</summary>
    Task<bool> PutDraftDetailsAsync(Guid tenantId, Guid connectionId, MailboxDetails details, Guid userId, CancellationToken cancellationToken);

    /// <summary>Inserts a mailbox job for the connection's Draft revision (or its Active one when no Draft exists); returns null when the connection has neither.</summary>
    Task<Guid?> InsertJobAsync(Guid tenantId, Guid connectionId, string kind, Guid userId, CancellationToken cancellationToken);

    /// <summary>Reads a job of the connection.</summary>
    Task<MailboxJobView?> GetJobAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken);
}

/// <summary>The intake (or project, or connection) is not reachable: always a 404.</summary>
public sealed class IntakeNotFoundException : Exception
{
    /// <summary>Creates the exception.</summary>
    public IntakeNotFoundException()
        : base("Not found.")
    {
    }
}

/// <summary>A validation failure: a 400 with stable problem codes.</summary>
public sealed class IntakeValidationException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="problems">The problems.</param>
    public IntakeValidationException(IReadOnlyList<IntakeRuleProblem> problems)
        : base("The intake is not valid.") => Problems = problems;

    /// <summary>The problems.</summary>
    public IReadOnlyList<IntakeRuleProblem> Problems { get; }
}

/// <summary>A conflict (duplicate name, wrong state): a 409 with a code.</summary>
public sealed class IntakeConflictException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The code.</param>
    public IntakeConflictException(string code)
        : base("Conflict: " + code) => Code = code;

    /// <summary>The code.</summary>
    public string Code { get; }
}

/// <summary>The caller lacks a permission the target needs: a 403 with a code.</summary>
public sealed class IntakeForbiddenException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The code.</param>
    public IntakeForbiddenException(string code)
        : base("Forbidden: " + code) => Code = code;

    /// <summary>The code.</summary>
    public string Code { get; }
}

/// <summary>The intake route service.</summary>
public sealed class IntakeService
{
    /// <summary>Permission to add to a queue.</summary>
    public const string QueuesManage = "queues.manage";

    /// <summary>Permission to start runs.</summary>
    public const string RunsStart = "runs.start";

    private static readonly HashSet<string> KnownKinds = new(StringComparer.OrdinalIgnoreCase) { "pdf", "png", "jpeg", "tiff", "csv", "xlsx" };

    private readonly IIntakeApiStore _store;
    private readonly IIntakeCallerContext _caller;
    private readonly IIntakeAudit _audit;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The store.</param>
    /// <param name="caller">The validated caller.</param>
    /// <param name="audit">The audit writer.</param>
    public IntakeService(IIntakeApiStore store, IIntakeCallerContext caller, IIntakeAudit audit)
    {
        _store = store;
        _caller = caller;
        _audit = audit;
    }

    /// <summary>Lists a project's intakes.</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intakes.</returns>
    public async Task<IReadOnlyList<IntakeView>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await RequireProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
        return await _store.ListAsync(_caller.TenantId, projectId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one intake (same 404 for missing, foreign tenant or other project).</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intake.</returns>
    public async Task<IntakeView> GetAsync(Guid projectId, Guid intakeId, CancellationToken cancellationToken)
    {
        await RequireIntakeAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        return await _store.GetAsync(_caller.TenantId, intakeId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
    }

    /// <summary>Lists recent messages of an intake.</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="state">An optional state filter.</param>
    /// <param name="take">At most this many (1 to 200, default 50).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The messages, newest first.</returns>
    public async Task<IReadOnlyList<IntakeMessageView>> ListMessagesAsync(Guid projectId, Guid intakeId, string? state, int? take, CancellationToken cancellationToken)
    {
        await RequireIntakeAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        if (state is not null && state is not (IntakeMessageStates.Claimed or IntakeMessageStates.Stored or IntakeMessageStates.Delivered or IntakeMessageStates.Refused or IntakeMessageStates.Skipped or IntakeMessageStates.Failed))
        {
            throw new IntakeValidationException(new[] { new IntakeRuleProblem("STATE_INVALID", "state") });
        }

        return await _store.ListMessagesAsync(_caller.TenantId, intakeId, state, Math.Clamp(take ?? 50, 1, 200), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates an intake (Stopped).</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The created intake.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Project reachable (else 404). Validate the request (settings rules, name, kinds) into a row.
    /// 2. The connection must be a mailbox connection of the tenant (else 400 CONNECTION_INVALID); the target must be in the intake's project (EI-C38).
    /// 3. The caller must hold the target's permission (EI-C39; else 403, audited Denied).
    /// 4. Audit intake.created (Granted, required) then insert.
    /// </remarks>
    public async Task<IntakeView> CreateAsync(Guid projectId, IntakeWriteRequest request, CancellationToken cancellationToken)
    {
        await RequireProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
        var row = Validate(Guid.NewGuid(), projectId, request);
        await CheckTargetsAsync(row, IntakeAuditEvents.Created, cancellationToken).ConfigureAwait(false);
        await WriteUserAuditAsync(Lifecycle(IntakeAuditEvents.Created, row, IntakeAuditEvents.Granted, null), required: true, cancellationToken).ConfigureAwait(false);
        await _store.InsertAsync(row, cancellationToken).ConfigureAwait(false);
        return await _store.GetAsync(_caller.TenantId, row.IntakeId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
    }

    /// <summary>Updates a Stopped or Paused intake.</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intake.</returns>
    public async Task<IntakeView> UpdateAsync(Guid projectId, Guid intakeId, IntakeWriteRequest request, CancellationToken cancellationToken)
    {
        var key = await RequireIntakeAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        if (key.Status == IntakeStatuses.Running)
        {
            throw new IntakeConflictException("INTAKE_RUNNING");
        }

        var row = Validate(intakeId, projectId, request);
        await CheckTargetsAsync(row, IntakeAuditEvents.Updated, cancellationToken).ConfigureAwait(false);
        await WriteUserAuditAsync(Lifecycle(IntakeAuditEvents.Updated, row, IntakeAuditEvents.Granted, null), required: true, cancellationToken).ConfigureAwait(false);
        if (!await _store.UpdateAsync(row, cancellationToken).ConfigureAwait(false))
        {
            throw new IntakeConflictException("INTAKE_RUNNING");
        }

        return await _store.GetAsync(_caller.TenantId, intakeId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
    }

    /// <summary>Deletes a Stopped or Paused intake that never stored a message (otherwise stop it instead).</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task DeleteAsync(Guid projectId, Guid intakeId, CancellationToken cancellationToken)
    {
        var key = await RequireIntakeAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        var attributes = new Dictionary<string, object?> { ["intakeId"] = intakeId, ["projectId"] = projectId, ["connectionId"] = key.ConnectionId, ["targetKind"] = key.TargetKind };
        if (key.Status == IntakeStatuses.Running)
        {
            await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Deleted, _caller.TenantId, projectId, IntakeAuditEvents.Denied, "INTAKE_RUNNING", attributes), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException("INTAKE_RUNNING");
        }

        await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Deleted, _caller.TenantId, projectId, IntakeAuditEvents.Granted, null, attributes), required: true, cancellationToken).ConfigureAwait(false);
        if (!await _store.DeleteAsync(_caller.TenantId, intakeId, cancellationToken).ConfigureAwait(false))
        {
            throw new IntakeConflictException("INTAKE_HAS_MESSAGES");
        }
    }

    /// <summary>Starts an intake (EI-C04, EI-C39).</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intake.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Reachable intake (else 404). The caller must still hold the target's permission (else 403, audited Denied).
    /// 2. The connection needs an ACTIVE Mailbox revision (else 409 CONNECTION_NOT_ACTIVE, audited Denied).
    /// 3. Audit intake.started (Granted, required), then set Running.
    /// </remarks>
    public async Task<IntakeView> StartAsync(Guid projectId, Guid intakeId, CancellationToken cancellationToken)
    {
        var key = await RequireIntakeAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        var attributes = new Dictionary<string, object?> { ["intakeId"] = intakeId };
        var permission = key.TargetKind == IntakeTargetKinds.Queue ? QueuesManage : RunsStart;
        if (!await _caller.HasPermissionAsync(permission, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Started, _caller.TenantId, projectId, IntakeAuditEvents.Denied, "TARGET_PERMISSION_MISSING", attributes), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeForbiddenException("TARGET_PERMISSION_MISSING");
        }

        if (!await _store.HasActiveMailboxRevisionAsync(_caller.TenantId, key.ConnectionId, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Started, _caller.TenantId, projectId, IntakeAuditEvents.Denied, IntakeReasonCodes.ConnectionNotActive, attributes), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(IntakeReasonCodes.ConnectionNotActive);
        }

        await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Started, _caller.TenantId, projectId, IntakeAuditEvents.Granted, null, attributes), required: true, cancellationToken).ConfigureAwait(false);
        await _store.SetStatusAsync(_caller.TenantId, intakeId, IntakeStatuses.Running, cancellationToken).ConfigureAwait(false);
        return await _store.GetAsync(_caller.TenantId, intakeId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
    }

    /// <summary>Stops an intake.</summary>
    /// <param name="projectId">The route project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intake.</returns>
    public async Task<IntakeView> StopAsync(Guid projectId, Guid intakeId, CancellationToken cancellationToken)
    {
        await RequireIntakeAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Stopped, _caller.TenantId, projectId, IntakeAuditEvents.Granted, null, new Dictionary<string, object?> { ["intakeId"] = intakeId }), required: true, cancellationToken).ConfigureAwait(false);
        await _store.SetStatusAsync(_caller.TenantId, intakeId, IntakeStatuses.Stopped, cancellationToken).ConfigureAwait(false);
        return await _store.GetAsync(_caller.TenantId, intakeId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
    }

    /// <summary>Reads a revision's mailbox details (same 404 for a foreign or missing connection).</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The details.</returns>
    public async Task<MailboxDetails> GetDetailsAsync(Guid connectionId, Guid revisionId, CancellationToken cancellationToken) =>
        await _store.GetDetailsAsync(_caller.TenantId, connectionId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();

    /// <summary>Saves the Draft revision's mailbox details (shape only here; the Runner applies the operator lists and the Broker the scope's hosts).</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="details">The details.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The saved details.</returns>
    /// <remarks>Steps: validate the shape per protocol (no plaintext mode exists); upsert on the Draft revision (none: 404).</remarks>
    public async Task<MailboxDetails> PutDraftDetailsAsync(Guid connectionId, MailboxDetails details, CancellationToken cancellationToken)
    {
        var normalized = ValidateDetails(details);
        if (!await _store.PutDraftDetailsAsync(_caller.TenantId, connectionId, normalized, _caller.UserId, cancellationToken).ConfigureAwait(false))
        {
            throw new IntakeNotFoundException();
        }

        return normalized;
    }

    /// <summary>Requests a Test or Discover job (ids only; the Runner runs it).</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="kind">test or discover.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pending job.</returns>
    public async Task<MailboxJobView> RequestJobAsync(Guid connectionId, string? kind, CancellationToken cancellationToken)
    {
        var normalized = string.Equals(kind, "test", StringComparison.OrdinalIgnoreCase) ? MailboxJobKinds.Test
            : string.Equals(kind, "discover", StringComparison.OrdinalIgnoreCase) ? MailboxJobKinds.Discover
            : throw new IntakeValidationException(new[] { new IntakeRuleProblem("KIND_INVALID", "kind") });
        var jobId = await _store.InsertJobAsync(_caller.TenantId, connectionId, normalized, _caller.UserId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
        return new MailboxJobView(jobId, normalized, "Pending", null, null, null, null);
    }

    /// <summary>Reads a job.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job.</returns>
    public async Task<MailboxJobView> GetJobAsync(Guid connectionId, Guid jobId, CancellationToken cancellationToken) =>
        await _store.GetJobAsync(_caller.TenantId, connectionId, jobId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();

    /// <summary>Validates mailbox details.</summary>
    /// <param name="details">The input.</param>
    /// <returns>The normalised details.</returns>
    /// <remarks>Steps: IMAP needs a server (1 to 253, no spaces or slashes), a port (default 993) and security implicitTls or startTls; Graph needs a mailbox address and port 443.</remarks>
    public static MailboxDetails ValidateDetails(MailboxDetails? details)
    {
        var problems = new List<IntakeRuleProblem>();
        var protocol = details?.Protocol?.Trim().ToLowerInvariant();
        if (protocol == MailboxProtocols.Imap)
        {
            var server = details!.Server?.Trim();
            var port = details.Port ?? 993;
            var security = details.Security?.Trim() ?? MailboxSecurityModes.ImplicitTls;
            if (string.IsNullOrEmpty(server) || server.Length > 253 || server.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '@' or '?' or '#'))
            {
                problems.Add(new IntakeRuleProblem("SERVER_INVALID", "server"));
            }

            if (port is < 1 or > 65535)
            {
                problems.Add(new IntakeRuleProblem("PORT_INVALID", "port"));
            }

            if (security is not (MailboxSecurityModes.ImplicitTls or MailboxSecurityModes.StartTls))
            {
                problems.Add(new IntakeRuleProblem("SECURITY_INVALID", "security"));
            }

            if (problems.Count > 0)
            {
                throw new IntakeValidationException(problems);
            }

            return new MailboxDetails(MailboxProtocols.Imap, server, port, security, null);
        }

        if (protocol == MailboxProtocols.Graph)
        {
            var mailbox = details!.MailboxAddress?.Trim();
            if (string.IsNullOrEmpty(mailbox) || mailbox.Length > 320 || mailbox.Count(c => c == '@') != 1 || mailbox.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '?' or '#'))
            {
                throw new IntakeValidationException(new[] { new IntakeRuleProblem("MAILBOX_INVALID", "mailboxAddress") });
            }

            return new MailboxDetails(MailboxProtocols.Graph, null, 443, null, mailbox);
        }

        throw new IntakeValidationException(new[] { new IntakeRuleProblem("PROTOCOL_INVALID", "protocol") });
    }

    /// <summary>Validates a write request into a row.</summary>
    private IntakeRow Validate(Guid intakeId, Guid projectId, IntakeWriteRequest? request)
    {
        if (request is null)
        {
            throw new IntakeValidationException(new[] { new IntakeRuleProblem("BODY_REQUIRED", "$") });
        }

        var settings = new IntakeSettings(
            request.Folder?.Trim() ?? string.Empty,
            request.ProcessedAction?.Trim() ?? IntakeProcessedActions.Keyword,
            string.IsNullOrWhiteSpace(request.MoveFolder) ? null : request.MoveFolder.Trim(),
            string.IsNullOrWhiteSpace(request.FromFilter) ? null : request.FromFilter.Trim(),
            string.IsNullOrWhiteSpace(request.SubjectContains) ? null : request.SubjectContains.Trim(),
            request.HasAttachment ?? false,
            request.PollIntervalSeconds ?? IntakeLimits.DefaultPollIntervalSeconds,
            request.MaxMessagesPerCycle ?? IntakeLimits.DefaultMaxMessagesPerCycle);
        var problems = IntakeRules.Check(settings).ToList();
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200 || name.Any(char.IsControl))
        {
            problems.Add(new IntakeRuleProblem("NAME_INVALID", "name"));
        }

        if (request.ConnectionId is null || request.ConnectionId == Guid.Empty)
        {
            problems.Add(new IntakeRuleProblem("CONNECTION_REQUIRED", "connectionId"));
        }

        string? kinds = null;
        if (request.AllowedKinds is { Count: > 0 } list)
        {
            if (list.Any(k => !KnownKinds.Contains(k ?? string.Empty)))
            {
                problems.Add(new IntakeRuleProblem("ALLOWED_KINDS_INVALID", "allowedKinds"));
            }
            else
            {
                kinds = string.Join(",", list.Select(k => k.ToLowerInvariant()).Distinct());
            }
        }

        var target = request.TargetKind?.Trim();
        if (target == IntakeTargetKinds.Queue ? request.TargetQueueId is null || request.TargetWorkflowId is not null
            : target == IntakeTargetKinds.Workflow ? request.TargetWorkflowId is null || request.TargetQueueId is not null
            : true)
        {
            problems.Add(new IntakeRuleProblem("TARGET_INVALID", "targetKind"));
        }

        if (problems.Count > 0)
        {
            throw new IntakeValidationException(problems);
        }

        return new IntakeRow(intakeId, _caller.TenantId, projectId, request.ConnectionId!.Value, name!, settings, kinds, target!, request.TargetQueueId, request.TargetWorkflowId, _caller.UserId);
    }

    /// <summary>Checks the connection and the target (EI-C38) and the caller's target permission (EI-C39).</summary>
    private async Task CheckTargetsAsync(IntakeRow row, string eventType, CancellationToken cancellationToken)
    {
        if (!await _store.IsMailboxConnectionAsync(row.TenantId, row.ConnectionId, cancellationToken).ConfigureAwait(false))
        {
            throw new IntakeValidationException(new[] { new IntakeRuleProblem("CONNECTION_INVALID", "connectionId") });
        }

        var (exists, targetProject) = row.TargetKind == IntakeTargetKinds.Queue
            ? await _store.FindQueueProjectAsync(row.TenantId, row.TargetQueueId!.Value, cancellationToken).ConfigureAwait(false)
            : await _store.FindWorkflowProjectAsync(row.TenantId, row.TargetWorkflowId!.Value, cancellationToken).ConfigureAwait(false);
        if (!exists || targetProject != row.ProjectId)
        {
            await WriteUserAuditAsync(Lifecycle(eventType, row, IntakeAuditEvents.Denied, "TARGET_PROJECT_MISMATCH"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeValidationException(new[] { new IntakeRuleProblem(targetProject is null && exists ? "TARGET_SHARED_NOT_ALLOWED" : "TARGET_NOT_IN_PROJECT", "targetId") });
        }

        var permission = row.TargetKind == IntakeTargetKinds.Queue ? QueuesManage : RunsStart;
        if (!await _caller.HasPermissionAsync(permission, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(Lifecycle(eventType, row, IntakeAuditEvents.Denied, "TARGET_PERMISSION_MISSING"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeForbiddenException("TARGET_PERMISSION_MISSING");
        }
    }

    /// <summary>Throws the same 404 when the project is not reachable.</summary>
    private async Task RequireProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || !await _caller.CanAccessProjectAsync(projectId, cancellationToken).ConfigureAwait(false))
        {
            throw new IntakeNotFoundException();
        }
    }

    /// <summary>Throws the same 404 unless the intake is of the tenant and the route's reachable project.</summary>
    private async Task<IntakeKey> RequireIntakeAsync(Guid projectId, Guid intakeId, CancellationToken cancellationToken)
    {
        await RequireProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
        var key = await _store.FindKeyAsync(_caller.TenantId, intakeId, cancellationToken).ConfigureAwait(false);
        return key is not null && key.ProjectId == projectId ? key : throw new IntakeNotFoundException();
    }

    /// <summary>Writes a route audit record with the request's user as the caller.</summary>
    /// <param name="record">The record.</param>
    /// <param name="required">True to throw on failure.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    private Task WriteUserAuditAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken) =>
        _audit.WriteAsync(record with { UserActor = true }, required, cancellationToken);

    /// <summary>A lifecycle audit record.</summary>
    private IntakeAuditRecord Lifecycle(string eventType, IntakeRow row, string outcome, string? reason) => new(
        eventType, row.TenantId, row.ProjectId, outcome, reason, new Dictionary<string, object?>
        {
            ["intakeId"] = row.IntakeId,
            ["projectId"] = row.ProjectId,
            ["connectionId"] = row.ConnectionId,
            ["targetKind"] = row.TargetKind,
            ["targetId"] = row.TargetQueueId ?? row.TargetWorkflowId,
        });
}
