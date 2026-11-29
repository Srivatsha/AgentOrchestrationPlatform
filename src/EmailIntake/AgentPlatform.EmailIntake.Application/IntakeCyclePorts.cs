// File: IntakeCyclePorts.cs
// The Runner-side ports of the intake cycle (threat model 5.3, 5.5; controls EI-C04, EI-C13, EI-C14, EI-C27, EI-C29..EI-C35, EI-C41, EI-C43):
//   * IIntakeRunnerStore: running intakes, the Active connection view, cycle rows, pause, the mailbox state (UIDVALIDITY, watermark, failure streak).
//   * IIntakeMessageStore: the insert-first claim with ClaimToken fencing, the content-hash and Message-ID lookups, the atomic Stored commit (lease re-checked
//     and audit written inside), settle (Refused/Skipped), server-mark bookkeeping and claim release.
//   * IIntakeCredentialSource: the run-less Broker lease of one cycle (host decision first, shape check, required delivery audit, revoke on dispose).
//   * IIntakeArtifactWriter: stores one accepted attachment in the artifact store, owned by the intake message (Q1).
//   * IIntakeRateLimiter: per-tenant message and byte counters (SQL).
//   * IIntakeAudit: every Runner-side audit event of section 7.
// Every id comes from rows the Runner reads; nothing comes from a request.

using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>One intake as the Runner sees it.</summary>
/// <param name="IntakeId">The intake.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="ConnectionId">The mailbox connection.</param>
/// <param name="Status">The status.</param>
/// <param name="Settings">The settings.</param>
/// <param name="AllowedKinds">The attachment allow-list text (null for the default).</param>
/// <param name="LastCycleAt">When the last cycle started, or null.</param>
public sealed record RunnerIntake(Guid IntakeId, Guid TenantId, Guid ProjectId, Guid ConnectionId, string Status, IntakeSettings Settings, string? AllowedKinds, DateTime? LastCycleAt);

/// <summary>The Active revision of a mailbox connection.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The Active revision.</param>
/// <param name="TargetType">The credential target type (must be Mailbox).</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="Target">The mailbox target.</param>
public sealed record MailboxConnectionView(Guid ConnectionId, Guid RevisionId, string TargetType, string ScopeName, MailboxTarget Target);

/// <summary>The stored mailbox state of an intake.</summary>
/// <param name="UidValidity">The last seen UIDVALIDITY.</param>
/// <param name="HighestUid">The watermark.</param>
/// <param name="ConsecutiveFailures">Consecutive failed cycles.</param>
public sealed record IntakeMailboxState(long UidValidity, long HighestUid, int ConsecutiveFailures);

/// <summary>The counts of one cycle.</summary>
/// <param name="Listed">Messages listed.</param>
/// <param name="Stored">Messages stored.</param>
/// <param name="Refused">Messages refused.</param>
/// <param name="Skipped">Messages skipped.</param>
public sealed record IntakeCycleCounts(int Listed, int Stored, int Refused, int Skipped);

/// <summary>The Runner's intake store.</summary>
public interface IIntakeRunnerStore
{
    /// <summary>Lists Running intakes of every tenant (the Runner is a service).</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intakes.</returns>
    Task<IReadOnlyList<RunnerIntake>> ListRunningAsync(CancellationToken cancellationToken);

    /// <summary>Re-reads one intake.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The intake, or null.</returns>
    Task<RunnerIntake?> FindAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken);

    /// <summary>Reads the Active revision of the connection with its mailbox details, or null when the connection has no Active revision or is archived.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The view, or null.</returns>
    Task<MailboxConnectionView?> FindActiveConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Inserts a Running cycle row (the Broker reads it to grant the lease).</summary>
    /// <param name="intake">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The cycle id.</returns>
    Task<Guid> StartCycleAsync(RunnerIntake intake, CancellationToken cancellationToken);

    /// <summary>Finishes a cycle row.</summary>
    /// <param name="cycleId">The cycle.</param>
    /// <param name="resultCode">OK or a code.</param>
    /// <param name="counts">The counts.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task FinishCycleAsync(Guid cycleId, string resultCode, IntakeCycleCounts counts, CancellationToken cancellationToken);

    /// <summary>Pauses a Running intake with a reason (no-op when not Running).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="reason">The reason code.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when it was Running and is now Paused.</returns>
    Task<bool> PauseAsync(Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken);

    /// <summary>Reads the mailbox state, or null before the first cycle.</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The state.</returns>
    Task<IntakeMailboxState?> GetMailboxStateAsync(Guid intakeId, CancellationToken cancellationToken);

    /// <summary>Resets the state for a new UIDVALIDITY (watermark 0).</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="uidValidity">The new UIDVALIDITY.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task ResetMailboxStateAsync(Guid intakeId, long uidValidity, CancellationToken cancellationToken);

    /// <summary>Records the outcome of a cycle in the failure streak.</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="failed">True for a failed cycle (increments), false to reset.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The streak after the update.</returns>
    Task<int> RecordCycleOutcomeAsync(Guid intakeId, bool failed, CancellationToken cancellationToken);
}

/// <summary>The identity of one message.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="IntakeId">The intake.</param>
/// <param name="UidValidity">The UIDVALIDITY (0 for Graph).</param>
/// <param name="Uid">The UID (0 for Graph).</param>
/// <param name="ProviderMessageId">The Graph id, or null.</param>
public sealed record IntakeMessageKey(Guid TenantId, Guid ProjectId, Guid IntakeId, long UidValidity, long Uid, string? ProviderMessageId);

/// <summary>The outcome of a claim.</summary>
public enum ClaimKind
{
    /// <summary>A new row was inserted; this Runner owns it.</summary>
    Claimed = 0,

    /// <summary>A stale claim was taken over (new token, Attempts + 1).</summary>
    TakenOver = 1,

    /// <summary>The row is settled; only the server mark may be outstanding.</summary>
    Settled = 2,

    /// <summary>Another Runner holds a fresh claim; leave the message alone.</summary>
    Busy = 3,
}

/// <summary>A claim answer.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="MessageId">The row id.</param>
/// <param name="Attempts">The attempts after this claim.</param>
/// <param name="State">The row state.</param>
/// <param name="ServerMarked">True when the server mark was recorded.</param>
public sealed record ClaimResult(ClaimKind Kind, Guid MessageId, int Attempts, string State, bool ServerMarked);

/// <summary>One attachment row of a Stored commit.</summary>
/// <param name="ArtifactId">The artifact.</param>
/// <param name="FileName">The sanitised display name.</param>
/// <param name="ContentType">The canonical type.</param>
/// <param name="SizeBytes">The size.</param>
/// <param name="Sha256">The plaintext digest.</param>
public sealed record StoredAttachmentRow(Guid ArtifactId, string FileName, string ContentType, long SizeBytes, string Sha256);

/// <summary>The Stored commit of one message.</summary>
/// <param name="MessageId">The row.</param>
/// <param name="ClaimToken">The claim token (fencing).</param>
/// <param name="IntakeId">The intake.</param>
/// <param name="Uid">The UID (for the watermark).</param>
/// <param name="ContentSha256">The raw content digest.</param>
/// <param name="MessageIdHeaderSha256">The Message-ID header digest, or null.</param>
/// <param name="SenderAddress">The sender address (erasable, EI-C48), or null.</param>
/// <param name="SenderDomain">The sender domain, or null.</param>
/// <param name="ReceivedAt">The server's internal date, or null.</param>
/// <param name="SizeBytes">The raw size.</param>
/// <param name="PayloadJson">The payload.</param>
/// <param name="Attachments">The stored attachments.</param>
/// <param name="RefusedAttachmentCount">The number of refused attachments.</param>
public sealed record StoredCommit(
    Guid MessageId, Guid ClaimToken, Guid IntakeId, long Uid, string ContentSha256, string? MessageIdHeaderSha256, string? SenderAddress, string? SenderDomain,
    DateTimeOffset? ReceivedAt, long SizeBytes, string PayloadJson, IReadOnlyList<StoredAttachmentRow> Attachments, int RefusedAttachmentCount);

/// <summary>A settled message that still needs its server mark.</summary>
/// <param name="MessageId">The row.</param>
/// <param name="Uid">The UID.</param>
/// <param name="ProviderMessageId">The Graph id, or null.</param>
/// <param name="State">The state (decides the keyword).</param>
/// <param name="Reason">The reason (FILTERED rows are never marked).</param>
public sealed record UnmarkedMessage(Guid MessageId, long Uid, string? ProviderMessageId, string State, string? Reason);

/// <summary>The intake message store (intake.Messages, intake.MessageAttachments).</summary>
public interface IIntakeMessageStore
{
    /// <summary>Insert-first claim (EI-C29).</summary>
    /// <param name="key">The identity.</param>
    /// <param name="claimToken">The new token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The claim answer.</returns>
    Task<ClaimResult> ClaimAsync(IntakeMessageKey key, Guid claimToken, CancellationToken cancellationToken);

    /// <summary>True when another Stored or Delivered row of the intake has this raw content digest (EI-C31).</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="contentSha256">The digest.</param>
    /// <param name="excludingMessageId">This message's row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True for a duplicate.</returns>
    Task<bool> HasStoredContentAsync(Guid intakeId, string contentSha256, Guid excludingMessageId, CancellationToken cancellationToken);

    /// <summary>True when another row of the intake carries this Message-ID digest (correlation only; EI-C31).</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="messageIdHeaderSha256">The digest.</param>
    /// <param name="excludingMessageId">This message's row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when seen before.</returns>
    Task<bool> HasMessageIdHeaderAsync(Guid intakeId, string messageIdHeaderSha256, Guid excludingMessageId, CancellationToken cancellationToken);

    /// <summary>Commits Stored atomically (EI-C30): inside one transaction the lease is re-checked, the row updated under the claim token, attachments inserted,
    /// the watermark advanced, and the required audit written BEFORE the commit (a failure of any rolls back).</summary>
    /// <param name="commit">The commit.</param>
    /// <param name="leaseStillHeld">Re-checks the intake lease.</param>
    /// <param name="writeAuditBeforeCommit">Writes intake.message.accepted (required).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when committed; false when the lease was lost or the token was stale.</returns>
    Task<bool> CommitStoredAsync(StoredCommit commit, Func<CancellationToken, Task<bool>> leaseStillHeld, Func<CancellationToken, Task> writeAuditBeforeCommit, CancellationToken cancellationToken);

    /// <summary>Settles a claimed row as Refused or Skipped under its token, advancing the watermark.</summary>
    /// <param name="messageId">The row.</param>
    /// <param name="claimToken">The token.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="uid">The UID.</param>
    /// <param name="state">Refused or Skipped.</param>
    /// <param name="reason">The reason code.</param>
    /// <param name="contentSha256">The raw digest when known.</param>
    /// <param name="senderDomain">The sender domain when known.</param>
    /// <param name="sizeBytes">The size.</param>
    /// <param name="receivedAt">The internal date.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the row moved (rowcount 1).</returns>
    Task<bool> SettleAsync(Guid messageId, Guid claimToken, Guid intakeId, long uid, string state, string reason, string? contentSha256, string? senderDomain, long sizeBytes, DateTimeOffset? receivedAt, CancellationToken cancellationToken);

    /// <summary>Gives a claim back so the next cycle retries the message at once (a crash or a transient failure; Attempts counts it).</summary>
    /// <param name="messageId">The row.</param>
    /// <param name="claimToken">The token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task ReleaseClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken);

    /// <summary>Deletes a claimed row that was never processed (rate limit or quota: not an attempt, nothing was read).</summary>
    /// <param name="messageId">The row.</param>
    /// <param name="claimToken">The token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task AbandonClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken);

    /// <summary>Records the server mark.</summary>
    /// <param name="messageId">The row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task MarkServerDoneAsync(Guid messageId, CancellationToken cancellationToken);

    /// <summary>Lists settled rows of this UIDVALIDITY whose server mark is outstanding (retried each cycle; EI-C32).</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="uidValidity">The UIDVALIDITY.</param>
    /// <param name="take">The maximum.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The rows.</returns>
    Task<IReadOnlyList<UnmarkedMessage>> ListUnmarkedAsync(Guid intakeId, long uidValidity, int take, CancellationToken cancellationToken);
}

/// <summary>The context of one cycle's (or one mailbox job's) credential request.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="IntakeId">The intake (Guid.Empty for a mailbox job).</param>
/// <param name="CycleId">The cycle the Broker reads (Guid.Empty for a mailbox job).</param>
/// <param name="Connection">The connection view (Active for a cycle; Draft or Active for a job).</param>
/// <param name="MailboxJobId">The mailbox Test or Discover job the Broker reads instead of a cycle, or null.</param>
public sealed record IntakeCredentialRequest(Guid TenantId, Guid IntakeId, Guid CycleId, MailboxConnectionView Connection, Guid? MailboxJobId = null);

/// <summary>A delivered credential and its lease (revoke on dispose).</summary>
public interface IIntakeCredentialLease : IAsyncDisposable
{
    /// <summary>The material.</summary>
    MailboxCredential Credential { get; }
}

/// <summary>The answer of a credential request.</summary>
/// <param name="Lease">The lease, or null when refused.</param>
/// <param name="RefusalCode">LEASE_UNAVAILABLE, SECRET_SHAPE_INVALID, HOST_NOT_LISTED, AUDIT_FAILED, or null.</param>
public sealed record IntakeCredentialResult(IIntakeCredentialLease? Lease, string? RefusalCode);

/// <summary>Refusal codes of the credential source that are not mailbox protocol codes.</summary>
public static class IntakeCredentialRefusals
{
    /// <summary>EI-R01: the Broker approved a different server or port than the one about to be dialled; the lease was revoked and nothing connected.</summary>
    public const string HostMismatch = "HOST_MISMATCH";
}

/// <summary>The run-less Broker lease of one cycle (EI-C02, EI-C05, EI-C06, EI-C13, EI-C14).</summary>
public interface IIntakeCredentialSource
{
    /// <summary>Requests the cycle's credential.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The lease or a refusal.</returns>
    Task<IntakeCredentialResult> AcquireAsync(IntakeCredentialRequest request, CancellationToken cancellationToken);
}

/// <summary>The answer of an attachment write.</summary>
/// <param name="ArtifactId">The artifact, or null.</param>
/// <param name="UnavailableCode">The artifact store's refusal (quota, disabled), or null.</param>
public sealed record IntakeArtifactResult(Guid? ArtifactId, string? UnavailableCode);

/// <summary>Stores accepted attachments in the artifact store, owned by the intake message (EI-C27, Q1).</summary>
public interface IIntakeArtifactWriter
{
    /// <summary>Writes one attachment.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The intake's project.</param>
    /// <param name="messageId">The intake message row.</param>
    /// <param name="contentType">The canonical sniffed type.</param>
    /// <param name="content">The bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The artifact id or a refusal.</returns>
    Task<IntakeArtifactResult> WriteAsync(Guid tenantId, Guid projectId, Guid messageId, string contentType, byte[] content, CancellationToken cancellationToken);
}

/// <summary>Per-tenant intake limits (EI-C41).</summary>
public interface IIntakeRateLimiter
{
    /// <summary>Consumes one message of <paramref name="bytes"/> from the tenant's minute and hour windows.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="bytes">The message size.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when within the limits (consumed); false when over (nothing consumed).</returns>
    Task<bool> TryConsumeAsync(Guid tenantId, long bytes, CancellationToken cancellationToken);
}

/// <summary>A Runner-side audit event of email intake.</summary>
/// <param name="EventType">The event type (IntakeAuditEvents).</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project, or null.</param>
/// <param name="Outcome">Granted, Denied or Error.</param>
/// <param name="ReasonCode">The reason, or null.</param>
/// <param name="Attributes">Allow-listed attributes (ids, counts, codes, sender DOMAIN only).</param>
/// <param name="UserActor">True when a person acted (a Platform API route): the audit caller is the request's user; false for the Runner or the dispatcher (the host's service client).</param>
public sealed record IntakeAuditRecord(string EventType, Guid TenantId, Guid? ProjectId, string Outcome, string? ReasonCode, IReadOnlyDictionary<string, object?> Attributes, bool UserActor = false);

/// <summary>Writes intake audit events (EI-C43).</summary>
public interface IIntakeAudit
{
    /// <summary>Writes one event.</summary>
    /// <param name="record">The event.</param>
    /// <param name="required">True to throw on failure (the caller then withholds the action).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task WriteAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken);

    /// <summary>Writes one event at most once per key and window (rate-limited, uidvalidity-changed). Never throws.</summary>
    /// <param name="record">The event.</param>
    /// <param name="key">The coalescing key.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task WriteCoalescedAsync(IntakeAuditRecord record, string key, CancellationToken cancellationToken);
}

/// <summary>The audit event types and outcomes of email intake (section 7).</summary>
public static class IntakeAuditEvents
{
    /// <summary>The intake category.</summary>
    public const string Category = "intake";

    /// <summary>Created.</summary>
    public const string Created = "intake.created";

    /// <summary>Updated.</summary>
    public const string Updated = "intake.updated";

    /// <summary>Deleted.</summary>
    public const string Deleted = "intake.deleted";

    /// <summary>Started.</summary>
    public const string Started = "intake.started";

    /// <summary>Stopped.</summary>
    public const string Stopped = "intake.stopped";

    /// <summary>Paused by the system.</summary>
    public const string Paused = "intake.paused";

    /// <summary>A message was accepted (required before commit).</summary>
    public const string MessageAccepted = "intake.message.accepted";

    /// <summary>A message was refused.</summary>
    public const string MessageRefused = "intake.message.refused";

    /// <summary>An attachment was refused.</summary>
    public const string AttachmentRefused = "intake.attachment.refused";

    /// <summary>A message was delivered (queue item or run): Granted only once the message really moved to Delivered (EI-R13); Error when a delivery failed or waits.</summary>
    public const string MessageDelivered = "intake.message.delivered";

    /// <summary>EI-R13: a delivery is about to be attempted (Granted, REQUIRED, written before the item or run is created, naming its id).</summary>
    public const string MessageDeliveryAttempted = "intake.message.delivery-attempted";

    /// <summary>UIDVALIDITY changed.</summary>
    public const string UidValidityChanged = "intake.uidvalidity-changed";

    /// <summary>The tenant limit was reached.</summary>
    public const string RateLimited = "intake.rate-limited";

    /// <summary>A cycle completed.</summary>
    public const string CycleCompleted = "intake.cycle.completed";

    /// <summary>The credential was delivered to the Runner (category credentials).</summary>
    public const string CredentialDelivered = "runner.mailbox.credential-delivered";

    /// <summary>EI-R04: a mailbox Test or Discover job was requested (category connectors; the wizard's event, registered by the Platform API's wizard audit types).</summary>
    public const string TestRequested = "connectors.test.requested";

    /// <summary>EI-R04: a Draft revision's mailbox details were saved, or the save was refused (category connectors).</summary>
    public const string MailboxDetailsSaved = "connectors.mailbox-details.saved";

    /// <summary>build-send-email-step: one email sent (or refused) for a connection's "Send a test email to me" (category email). The Runner writes it for the attempt; the Platform API writes it, Denied, when it refuses the request.</summary>
    public const string EmailSent = "email.sent";

    /// <summary>The email category (the event above).</summary>
    public const string EmailCategory = "email";

    /// <summary>The connectors category (the two events above).</summary>
    public const string ConnectorsCategory = "connectors";

    /// <summary>Granted outcome.</summary>
    public const string Granted = "Granted";

    /// <summary>Denied outcome.</summary>
    public const string Denied = "Denied";

    /// <summary>Error outcome.</summary>
    public const string Error = "Error";
}
