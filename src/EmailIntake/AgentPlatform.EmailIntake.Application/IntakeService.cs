// File: IntakeService.cs
// The Platform API's intake logic (threat model 5.6, controls EI-C04, EI-C15, EI-C37, EI-C38, EI-C39, EI-C42, EI-C43): create, list, get, update, delete, start, stop and
// the recent-messages view of a project's intakes, plus the mailbox connection's details and its Test/Discover job requests. No business logic lives in the controller.
//   * Identity and tenant come only from IIntakeCallerContext (the validated principal); the route's project must pass IProjectAccessPolicy; an unreachable project, an
//     intake of another project or tenant, and a missing intake are the SAME IntakeNotFoundException (404).
//   * intake.manage is the route policy (Admin only, Q3); the creator must ALSO hold queues.manage (queue target) or runs.start (workflow target); re-checked at start.
//   * The target queue or workflow must be in the SAME tenant and the intake's project; a tenant-shared queue (no project) is refused (EI-C38).
//   * Start requires the connection's ACTIVE (second-person approved) Mailbox revision (EI-C04).
//   * Create and start require the intake's project to have an APPROVED link to the mailbox connection (build-project-connections): 409 PROJECT_NOT_LINKED, audited Denied.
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
/// <param name="Send">build-send-email-step: "This connection can send email" (SMTP server, port, security and the Send as address), or null when the connection does not send. IMAP only.</param>
public sealed record MailboxDetails(string? Protocol, string? Server, int? Port, string? Security, string? MailboxAddress, MailboxSendDetails? Send = null);

/// <summary>The send half of a mailbox connection's details (SMTP; no secret: the login is vault material issued per project link).</summary>
/// <param name="SmtpServer">The SMTP server name.</param>
/// <param name="SmtpPort">The SMTP port (587 STARTTLS, 465 TLS; 25 with no security only in Development).</param>
/// <param name="SmtpSecurity">startTls, implicitTls or none.</param>
/// <param name="SendAs">The From address of every message sent through the connection.</param>
public sealed record MailboxSendDetails(string? SmtpServer, int? SmtpPort, string? SmtpSecurity, string? SendAs);

/// <summary>A mailbox Test or Discover job as the API returns it.</summary>
/// <param name="JobId">The job.</param>
/// <param name="Kind">Test or Discover.</param>
/// <param name="Status">Pending, Running, Completed or Expired.</param>
/// <param name="ResultCode">OK or a code, or null.</param>
/// <param name="KeywordsSupported">Test: the server accepts custom keywords.</param>
/// <param name="MoveSupported">Test: the server supports MOVE.</param>
/// <param name="Folders">Discover: folder names.</param>
/// <param name="Message">SendTest: the plain sentence of the finished job's result code (build-send-email-step); null for the other kinds and while the job is not finished.</param>
public sealed record MailboxJobView(Guid JobId, string Kind, string Status, string? ResultCode, bool? KeywordsSupported, bool? MoveSupported, IReadOnlyList<string>? Folders, string? Message = null);

/// <summary>What the Platform API needs to know about a connection to refuse or accept a send test (build-send-email-step).</summary>
/// <param name="ActiveRevisionId">The Active (approved) revision, or null when the connection has none.</param>
/// <param name="SendEnabled">True when that Active revision has approved SMTP send details.</param>
public sealed record SendTestConnectionState(Guid? ActiveRevisionId, bool SendEnabled);

/// <summary>The revision a mailbox job tests.</summary>
/// <param name="RevisionId">The revision.</param>
/// <param name="Status">Draft or Active.</param>
public sealed record MailboxJobRevision(Guid RevisionId, string Status);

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

    /// <summary>True when the project has a LIVE link to the connection with an Approved revision (build-project-connections: a project reaches a connection only through its approved link).</summary>
    Task<bool> HasApprovedProjectLinkAsync(Guid tenantId, Guid projectId, Guid connectionId, CancellationToken cancellationToken);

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

    /// <summary>The Draft revision of a (not archived) Mailbox connection of the tenant, or null.</summary>
    Task<Guid?> FindDraftRevisionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>The revision a mailbox job would test: the connection's Draft revision, or its Active one when no Draft exists; null when it has neither.</summary>
    Task<MailboxJobRevision?> FindJobRevisionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Inserts a mailbox job for that revision while it still qualifies, copying its details into the job's snapshot (EI-R01); false when it no longer qualifies.</summary>
    Task<bool> InsertJobAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, string kind, Guid userId, CancellationToken cancellationToken);

    /// <summary>Reads a job of the connection.</summary>
    Task<MailboxJobView?> GetJobAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>build-send-email-step: whether a (not archived) Mailbox connection of the tenant has an Active revision and whether that revision can send; null when the connection is not a Mailbox connection of the tenant or is archived.</summary>
    Task<SendTestConnectionState?> FindSendTestStateAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>build-send-email-step: the email address on record for a user of the tenant (read from the user record, never from a request); null when the user is not a member or has none.</summary>
    Task<string?> FindUserEmailAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>build-send-email-step: inserts a SendTest job for the connection's Active revision while it is still Active and can send, copying its approved SMTP details and the recipient into the job's snapshot; false when it no longer qualifies.</summary>
    Task<bool> InsertSendTestJobAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, Guid userId, string recipient, CancellationToken cancellationToken);

    /// <summary>build-send-email-step (F8): whether a SendTest job of the connection (same tenant) is still Pending or Running.</summary>
    Task<bool> HasOpenSendTestJobAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);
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

/// <summary>A request refused because one of its kind is already open (a send-test job still Pending or Running): a 429 with a code.</summary>
public sealed class IntakeRateLimitedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The code.</param>
    public IntakeRateLimitedException(string code)
        : base("Rate limited: " + code) => Code = code;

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
    /// 2. The connection must be a mailbox connection of the tenant (else 400 CONNECTION_INVALID); on create the project must have an approved link to it (else 409 PROJECT_NOT_LINKED); the target must be in the intake's project (EI-C38).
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
    /// 2b. The intake's project needs an approved link to the connection (else 409 PROJECT_NOT_LINKED, audited Denied).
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

        if (!await _store.HasApprovedProjectLinkAsync(_caller.TenantId, projectId, key.ConnectionId, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(new IntakeAuditRecord(IntakeAuditEvents.Started, _caller.TenantId, projectId, IntakeAuditEvents.Denied, IntakeReasonCodes.ProjectNotLinked, attributes), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(IntakeReasonCodes.ProjectNotLinked);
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

    /// <summary>Saves the Draft revision's mailbox details (shape only here; the Runner applies the fixed protections, and the Runner and the Broker bind the login to the approved revision's server and port).</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="details">The details.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The saved details.</returns>
    /// <remarks>
    /// Steps (EI-R04: audited like every connector change):
    /// 1. Validate the shape per protocol (no plaintext mode exists); a problem is audited Denied with its first code (best effort), then 400.
    /// 2. Find the connection's Draft revision (none, foreign or archived: audited Denied NOT_FOUND, then the same 404).
    /// 3. Write connectors.mailbox-details.saved Granted (REQUIRED: a failed write changes nothing), then upsert on the Draft revision; the Draft gone in between:
    ///    an Error record and the 404.
    /// </remarks>
    public async Task<MailboxDetails> PutDraftDetailsAsync(Guid connectionId, MailboxDetails details, CancellationToken cancellationToken)
    {
        MailboxDetails normalized;
        try
        {
            normalized = ValidateDetails(details);
        }
        catch (IntakeValidationException ex)
        {
            await WriteUserAuditAsync(DetailsSaved(connectionId, null, null, IntakeAuditEvents.Denied, ex.Problems.FirstOrDefault()?.Code ?? "DETAILS_INVALID"), required: false, cancellationToken).ConfigureAwait(false);
            throw;
        }

        var revisionId = await _store.FindDraftRevisionAsync(_caller.TenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (revisionId is null)
        {
            await WriteUserAuditAsync(DetailsSaved(connectionId, null, normalized, IntakeAuditEvents.Denied, "NOT_FOUND"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeNotFoundException();
        }

        await WriteUserAuditAsync(DetailsSaved(connectionId, revisionId, normalized, IntakeAuditEvents.Granted, null), required: true, cancellationToken).ConfigureAwait(false);
        if (!await _store.PutDraftDetailsAsync(_caller.TenantId, connectionId, normalized, _caller.UserId, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(DetailsSaved(connectionId, revisionId, normalized, IntakeAuditEvents.Error, "NOT_FOUND"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeNotFoundException();
        }

        return normalized;
    }

    /// <summary>Requests a Test or Discover job (ids only; the Runner runs it).</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="kind">test, discover or sendTest (build-send-email-step: RequestSendTestAsync).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pending job.</returns>
    /// <remarks>
    /// Steps (EI-R04: connectors.test.requested, kind MailboxTest or MailboxDiscover, as the wizard's test requests):
    /// 1. The kind must be test or discover (else audited Denied KIND_INVALID, 400).
    /// 2. Find the revision the job tests (Draft, else Active; none: audited Denied NOT_FOUND, the same 404).
    /// 3. Write the Granted record (REQUIRED) naming the job id, then insert the job with the revision's details snapshot; the revision gone in between: Error, 404.
    /// </remarks>
    public async Task<MailboxJobView> RequestJobAsync(Guid connectionId, string? kind, CancellationToken cancellationToken)
    {
        if (string.Equals(kind, SendTestCodes.RequestKind, StringComparison.OrdinalIgnoreCase))
        {
            return await RequestSendTestAsync(connectionId, cancellationToken).ConfigureAwait(false);
        }

        var normalized = string.Equals(kind, "test", StringComparison.OrdinalIgnoreCase) ? MailboxJobKinds.Test
            : string.Equals(kind, "discover", StringComparison.OrdinalIgnoreCase) ? MailboxJobKinds.Discover
            : null;
        if (normalized is null)
        {
            await WriteUserAuditAsync(TestRequested(connectionId, null, null, null, null, IntakeAuditEvents.Denied, "KIND_INVALID"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeValidationException(new[] { new IntakeRuleProblem("KIND_INVALID", "kind") });
        }

        var revision = await _store.FindJobRevisionAsync(_caller.TenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (revision is null)
        {
            await WriteUserAuditAsync(TestRequested(connectionId, null, null, normalized, null, IntakeAuditEvents.Denied, "NOT_FOUND"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeNotFoundException();
        }

        var jobId = Guid.NewGuid();
        await WriteUserAuditAsync(TestRequested(connectionId, revision.RevisionId, jobId, normalized, revision.Status, IntakeAuditEvents.Granted, null), required: true, cancellationToken).ConfigureAwait(false);
        if (!await _store.InsertJobAsync(_caller.TenantId, connectionId, revision.RevisionId, jobId, normalized, _caller.UserId, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(TestRequested(connectionId, revision.RevisionId, jobId, normalized, revision.Status, IntakeAuditEvents.Error, "NOT_FOUND"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeNotFoundException();
        }

        return new MailboxJobView(jobId, normalized, "Pending", null, null, null, null);
    }

    /// <summary>Requests "Send a test email to me": one fixed message to the signed-in user's own address through the connection's approved SMTP details.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pending SendTest job.</returns>
    /// <remarks>
    /// Steps (the recipient is NEVER read from the request: the route carries only the connection and the caller comes from the validated principal):
    /// 1. Read the connection's state (a Mailbox connection of the tenant, not archived): none is audited Denied NOT_FOUND (email.sent, test, caller) and the same 404 as any missing connection.
    /// 2. No Active revision: audited Denied CONNECTION_NOT_APPROVED, 409. Active but not set up to send: audited Denied SEND_NOT_ENABLED, 409.
    /// 3. Read the caller's own address from the user record; none, or one that is not a valid single address: audited Denied USER_EMAIL_MISSING, 409.
    /// 4. A SendTest job of the connection already Pending or Running: audited Denied TEST_RATE_LIMITED (before any Granted record), 429. A finished job (Completed or Expired) does not block.
    /// 5. Write connectors.test.requested Granted (REQUIRED, kind MailboxSendTest, naming the job id), then insert the job with the SMTP snapshot and the recipient; the insert itself also refuses while another is open
    ///    (race-safe: NOT EXISTS in the one statement), so a concurrent loser is audited Error TEST_RATE_LIMITED and answered 429; the revision gone in between: Error, 409 CONNECTION_NOT_APPROVED.
    /// The Runner writes the email.sent record of the attempt itself (Granted before the connection is opened; Denied or Error with the stable code otherwise), with test=true and the caller's user id.
    /// </remarks>
    private async Task<MailboxJobView> RequestSendTestAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var state = await _store.FindSendTestStateAsync(_caller.TenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            await WriteUserAuditAsync(SendTestDenied(connectionId, "NOT_FOUND"), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeNotFoundException();
        }

        if (state.ActiveRevisionId is not { } revisionId)
        {
            await WriteUserAuditAsync(SendTestDenied(connectionId, SendTestCodes.ConnectionNotApproved), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(SendTestCodes.ConnectionNotApproved);
        }

        if (!state.SendEnabled)
        {
            await WriteUserAuditAsync(SendTestDenied(connectionId, SendTestCodes.SendNotEnabled), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(SendTestCodes.SendNotEnabled);
        }

        var recipient = (await _store.FindUserEmailAsync(_caller.TenantId, _caller.UserId, cancellationToken).ConfigureAwait(false))?.Trim();
        if (string.IsNullOrEmpty(recipient) || !OutgoingMailRules.IsValidAddress(recipient))
        {
            await WriteUserAuditAsync(SendTestDenied(connectionId, SendTestCodes.UserEmailMissing), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(SendTestCodes.UserEmailMissing);
        }

        if (await _store.HasOpenSendTestJobAsync(_caller.TenantId, connectionId, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(SendTestDenied(connectionId, SendTestCodes.TestRateLimited), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeRateLimitedException(SendTestCodes.TestRateLimited);
        }

        var jobId = Guid.NewGuid();
        await WriteUserAuditAsync(TestRequested(connectionId, revisionId, jobId, MailboxJobKinds.SendTest, "Active", IntakeAuditEvents.Granted, null), required: true, cancellationToken).ConfigureAwait(false);
        if (!await _store.InsertSendTestJobAsync(_caller.TenantId, connectionId, revisionId, jobId, _caller.UserId, recipient, cancellationToken).ConfigureAwait(false))
        {
            if (await _store.HasOpenSendTestJobAsync(_caller.TenantId, connectionId, cancellationToken).ConfigureAwait(false))
            {
                await WriteUserAuditAsync(TestRequested(connectionId, revisionId, jobId, MailboxJobKinds.SendTest, "Active", IntakeAuditEvents.Error, SendTestCodes.TestRateLimited), required: false, cancellationToken).ConfigureAwait(false);
                throw new IntakeRateLimitedException(SendTestCodes.TestRateLimited);
            }

            await WriteUserAuditAsync(TestRequested(connectionId, revisionId, jobId, MailboxJobKinds.SendTest, "Active", IntakeAuditEvents.Error, SendTestCodes.ConnectionNotApproved), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(SendTestCodes.ConnectionNotApproved);
        }

        return new MailboxJobView(jobId, MailboxJobKinds.SendTest, "Pending", null, null, null, null);
    }

    /// <summary>Reads a job.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job; a finished SendTest job also carries its plain Message.</returns>
    public async Task<MailboxJobView> GetJobAsync(Guid connectionId, Guid jobId, CancellationToken cancellationToken)
    {
        var view = await _store.GetJobAsync(_caller.TenantId, connectionId, jobId, cancellationToken).ConfigureAwait(false) ?? throw new IntakeNotFoundException();
        return view.Kind == MailboxJobKinds.SendTest && view.ResultCode is { } code ? view with { Message = SendTestText.For(code) } : view;
    }

    /// <summary>Validates mailbox details.</summary>
    /// <param name="details">The input.</param>
    /// <returns>The normalised details.</returns>
    /// <remarks>Steps: apply the one details rule set (MailboxDetailsRules, shared with the connection wizard); any problem is a validation failure with codes and fields only.</remarks>
    public static MailboxDetails ValidateDetails(MailboxDetails? details)
    {
        var (value, problems) = MailboxDetailsRules.Check(details?.Protocol, details?.Server, details?.Port, details?.Security, details?.MailboxAddress);
        if (value is null)
        {
            throw new IntakeValidationException(problems);
        }

        MailboxSendDetails? send = null;
        if (details?.Send is { } requested)
        {
            // build-send-email-step: SMTP send details ride with an IMAP revision only (Microsoft 365 sending is a follow-up) and use the one SMTP rule set.
            var sendProblems = new List<IntakeRuleProblem>();
            if (value.Protocol != MailboxProtocols.Imap)
            {
                sendProblems.Add(new IntakeRuleProblem("SEND_NOT_AVAILABLE", "send"));
            }
            else
            {
                var (smtp, smtpProblems) = SmtpDetailsRules.Check(requested.SmtpServer, requested.SmtpPort, requested.SmtpSecurity, requested.SendAs);
                sendProblems.AddRange(smtpProblems);
                send = smtp is null ? null : new MailboxSendDetails(smtp.Server, smtp.Port, smtp.Security, smtp.SendAs);
            }

            if (sendProblems.Count > 0)
            {
                throw new IntakeValidationException(sendProblems);
            }
        }

        return new MailboxDetails(value.Protocol, value.Server, value.Port, value.Security, value.MailboxAddress, send);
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

        // build-project-connections: a project reaches a mailbox only through its approved link (409 PROJECT_NOT_LINKED, audited Denied). Checked on create; start checks it again.
        if (eventType == IntakeAuditEvents.Created && !await _store.HasApprovedProjectLinkAsync(row.TenantId, row.ProjectId, row.ConnectionId, cancellationToken).ConfigureAwait(false))
        {
            await WriteUserAuditAsync(Lifecycle(eventType, row, IntakeAuditEvents.Denied, IntakeReasonCodes.ProjectNotLinked), required: false, cancellationToken).ConfigureAwait(false);
            throw new IntakeConflictException(IntakeReasonCodes.ProjectNotLinked);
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

    /// <summary>A connectors.mailbox-details.saved record: ids, the protocol and the server and port (never a user name or secret: none exists in the details).</summary>
    private IntakeAuditRecord DetailsSaved(Guid connectionId, Guid? revisionId, MailboxDetails? details, string outcome, string? reason) => new(
        IntakeAuditEvents.MailboxDetailsSaved, _caller.TenantId, null, outcome, reason, new Dictionary<string, object?>
        {
            ["connectionId"] = connectionId,
            ["revisionId"] = revisionId,
            ["protocol"] = details?.Protocol,
            ["host"] = details?.Server is { } server ? server + ":" + details.Port : null,
        });

    /// <summary>A connectors.test.requested record of a mailbox job (the wizard's attribute set).</summary>
    private IntakeAuditRecord TestRequested(Guid connectionId, Guid? revisionId, Guid? jobId, string? kind, string? revisionState, string outcome, string? reason) => new(
        IntakeAuditEvents.TestRequested, _caller.TenantId, null, outcome, reason, new Dictionary<string, object?>
        {
            ["connectionId"] = connectionId,
            ["revisionId"] = revisionId,
            ["testId"] = jobId,
            ["kind"] = kind is null ? null : "Mailbox" + kind,
            ["revisionState"] = revisionState,
        });

    /// <summary>The email.sent record of a refused send-test request: Denied, test=true, the caller's user id, the connection and the stable reason (no address, no server).</summary>
    private IntakeAuditRecord SendTestDenied(Guid connectionId, string reason) => new(
        IntakeAuditEvents.EmailSent, _caller.TenantId, null, IntakeAuditEvents.Denied, reason, new Dictionary<string, object?>
        {
            ["connectionId"] = connectionId,
            ["test"] = true,
            ["callerUserId"] = _caller.UserId,
            ["recipientCount"] = 0,
        });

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
