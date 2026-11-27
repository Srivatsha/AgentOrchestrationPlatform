// File: EmailIntakeCycleService.cs
// ONE poll cycle of one intake in the Runner (threat model 5.3-5.5; controls EI-C04, EI-C13, EI-C25, EI-C27, EI-C29..EI-C35, EI-C41, EI-C43, EI-C44). The caller
// (EmailIntakeWorker) already holds the SQL lease runner:email-intake:<intakeId>; this service re-checks it before every commit and every server mark.
// Order of a cycle:
//   1. the connection must still be Active (else the intake is paused CONNECTION_NOT_ACTIVE and NOTHING is sent anywhere);
//   2. a Running cycle row is inserted (the Broker reads it), the credential is leased for this cycle only, the mailbox is connected (TLS, bound host);
//   3. the folder is opened; a changed UIDVALIDITY is audited and resets the watermark; Keyword mode needs keyword support;
//   4. settled messages whose server mark is outstanding are marked (a crash after commit never creates a second item);
//   5. new messages above the watermark, oldest first, at most MaxMessagesPerCycle, each through the pipeline of section 5.5;
//   6. finally: the lease is revoked on EVERY path (success, failure, cancellation, lease loss), the cycle row finished and intake.cycle.completed audited.
// Logs carry ids, counts and codes only: never an address, subject, body, filename, folder name or credential (EI-C44).

using System.Security.Cryptography;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Runs one intake cycle.</summary>
public sealed class EmailIntakeCycleService
{
    /// <summary>Consecutive failed cycles after which the intake is paused.</summary>
    public const int PauseAfterFailures = 3;

    private readonly IIntakeRunnerStore _intakes;
    private readonly IIntakeMessageStore _messages;
    private readonly IIntakeCredentialSource _credentials;
    private readonly IEnumerable<IMailboxClientFactory> _factories;
    private readonly IMailParser _parser;
    private readonly IIntakeArtifactWriter _artifacts;
    private readonly IIntakeRateLimiter _rateLimiter;
    private readonly IIntakeAudit _audit;
    private readonly EmailIntakeOptions _options;
    private readonly ILogger<EmailIntakeCycleService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="intakes">The intake store.</param>
    /// <param name="messages">The message store.</param>
    /// <param name="credentials">The credential source.</param>
    /// <param name="factories">The mailbox client factories (IMAP, Graph).</param>
    /// <param name="parser">The MIME parser.</param>
    /// <param name="artifacts">The attachment writer.</param>
    /// <param name="rateLimiter">The tenant limits.</param>
    /// <param name="audit">The audit writer.</param>
    /// <param name="options">The options.</param>
    /// <param name="logger">The logger.</param>
    public EmailIntakeCycleService(
        IIntakeRunnerStore intakes,
        IIntakeMessageStore messages,
        IIntakeCredentialSource credentials,
        IEnumerable<IMailboxClientFactory> factories,
        IMailParser parser,
        IIntakeArtifactWriter artifacts,
        IIntakeRateLimiter rateLimiter,
        IIntakeAudit audit,
        EmailIntakeOptions options,
        ILogger<EmailIntakeCycleService> logger)
    {
        _intakes = intakes;
        _messages = messages;
        _credentials = credentials;
        _factories = factories;
        _parser = parser;
        _artifacts = artifacts;
        _rateLimiter = rateLimiter;
        _audit = audit;
        _options = options;
        _logger = logger;
    }

    /// <summary>Runs one cycle.</summary>
    /// <param name="intake">The intake (re-read by the caller under the lease).</param>
    /// <param name="leaseStillHeld">Re-checks the intake lease.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result code (OK or a code) and the counts.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Status must be Running; the connection must have an Active Mailbox revision, else pause CONNECTION_NOT_ACTIVE (audited) and return before any lease.
    /// 2. Insert the cycle row; acquire the credential (refusal: finish LEASE_UNAVAILABLE or the code, count a failure, pause after three).
    /// 3. Connect through the protocol's factory; open the folder; UIDVALIDITY handling; Keyword mode without keyword support pauses KEYWORDS_NOT_SUPPORTED.
    /// 4. Retry outstanding server marks, then process new messages one by one (ProcessMessageAsync), stopping on lease loss or the tenant limit.
    /// 5. Finally: dispose the client, revoke the lease (dispose), finish the cycle row, record the failure streak and audit the cycle.
    /// </remarks>
    public async Task<(string ResultCode, IntakeCycleCounts Counts)> RunCycleAsync(RunnerIntake intake, Func<CancellationToken, Task<bool>> leaseStillHeld, CancellationToken cancellationToken)
    {
        var counts = new MutableCounts();
        if (intake.Status != IntakeStatuses.Running)
        {
            return (IntakeReasonCodes.IntakeNotRunning, counts.Freeze());
        }

        var connection = await _intakes.FindActiveConnectionAsync(intake.TenantId, intake.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (connection is null || connection.TargetType != "Mailbox")
        {
            await PauseAsync(intake, IntakeReasonCodes.ConnectionNotActive, cancellationToken).ConfigureAwait(false);
            return (IntakeReasonCodes.ConnectionNotActive, counts.Freeze());
        }

        var cycleId = await _intakes.StartCycleAsync(intake, cancellationToken).ConfigureAwait(false);
        var resultCode = "OK";
        IIntakeCredentialLease? lease = null;
        IMailboxClient? client = null;
        try
        {
            var credential = await _credentials.AcquireAsync(new IntakeCredentialRequest(intake.TenantId, intake.IntakeId, cycleId, connection), cancellationToken).ConfigureAwait(false);
            if (credential.Lease is null)
            {
                resultCode = credential.RefusalCode ?? "LEASE_UNAVAILABLE";
                if (resultCode == IntakeReasonCodes.LoginNotInVault)
                {
                    // build-project-connections R3-B5: the intake's login is not in the vault yet: pause at once (retrying cannot help until a vault team stores it); a person restarts the intake.
                    await PauseAsync(intake, IntakeReasonCodes.LoginNotInVault, cancellationToken).ConfigureAwait(false);
                }

                if (resultCode == IntakeReasonCodes.ProjectNotLinked)
                {
                    // build-project-connections D4: the project's link to this mailbox connection is gone or unusable: pause the intake at once (a project admin links it again and restarts it); retrying cannot help.
                    await PauseAsync(intake, IntakeReasonCodes.ProjectNotLinked, cancellationToken).ConfigureAwait(false);
                }

                return (resultCode, counts.Freeze());
            }

            lease = credential.Lease;
            var factory = _factories.FirstOrDefault(f => f.Supports(connection.Target.Protocol));
            if (factory is null)
            {
                resultCode = MailboxErrorCodes.ProviderDisabled;
                return (resultCode, counts.Freeze());
            }

            client = await factory.ConnectAsync(connection.Target, lease.Credential, cancellationToken).ConfigureAwait(false);
            var folder = await client.OpenFolderAsync(intake.Settings.Folder, cancellationToken).ConfigureAwait(false);
            if (intake.Settings.ProcessedAction == IntakeProcessedActions.Keyword && !folder.KeywordsSupported)
            {
                resultCode = MailboxErrorCodes.KeywordsNotSupported;
                await PauseAsync(intake, resultCode, cancellationToken).ConfigureAwait(false);
                return (resultCode, counts.Freeze());
            }

            var state = await _intakes.GetMailboxStateAsync(intake.IntakeId, cancellationToken).ConfigureAwait(false);
            if (state is null || state.UidValidity != folder.UidValidity)
            {
                if (state is not null)
                {
                    await _audit.WriteCoalescedAsync(
                        new IntakeAuditRecord(IntakeAuditEvents.UidValidityChanged, intake.TenantId, intake.ProjectId, IntakeAuditEvents.Granted, null, new Dictionary<string, object?> { ["intakeId"] = intake.IntakeId }),
                        "uidvalidity:" + intake.IntakeId.ToString("N"), cancellationToken).ConfigureAwait(false);
                    _logger.LogWarning("Intake {IntakeId}: the folder's UIDVALIDITY changed; the watermark is reset and content hashes prevent duplicates.", intake.IntakeId);
                }

                await _intakes.ResetMailboxStateAsync(intake.IntakeId, folder.UidValidity, cancellationToken).ConfigureAwait(false);
                state = new IntakeMailboxState(folder.UidValidity, 0, state?.ConsecutiveFailures ?? 0);
            }

            var moveFolder = intake.Settings.ProcessedAction == IntakeProcessedActions.Move ? intake.Settings.MoveFolder : null;
            if (!await RetryMarksAsync(intake, client, folder.UidValidity, moveFolder, leaseStillHeld, cancellationToken).ConfigureAwait(false))
            {
                resultCode = "LEASE_LOST";
                return (resultCode, counts.Freeze());
            }

            var max = Math.Clamp(intake.Settings.MaxMessagesPerCycle, 1, IntakeLimits.DefaultMaxMessagesPerCycle);
            var listed = await client.ListNewAsync(state.HighestUid, max, cancellationToken).ConfigureAwait(false);
            counts.Listed = listed.Count;
            var classifier = new AttachmentClassifier(AttachmentClassifier.ParseAllowList(intake.AllowedKinds));
            foreach (var message in listed)
            {
                if (!await leaseStillHeld(cancellationToken).ConfigureAwait(false))
                {
                    resultCode = "LEASE_LOST";
                    break;
                }

                var outcome = await ProcessMessageAsync(intake, client, folder.UidValidity, message, moveFolder, classifier, leaseStillHeld, counts, cancellationToken).ConfigureAwait(false);
                if (outcome is not null)
                {
                    resultCode = outcome;
                    break;
                }
            }

            return (resultCode, counts.Freeze());
        }
        catch (MailboxException ex)
        {
            resultCode = ex.Code;
            _logger.LogWarning("Intake {IntakeId} cycle {CycleId} ended with mailbox code {Code}.", intake.IntakeId, cycleId, ex.Code);
            return (resultCode, counts.Freeze());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            resultCode = "CANCELLED";
            throw;
        }
        catch (Exception ex)
        {
            resultCode = "CYCLE_FAILED";
            _logger.LogError("Intake {IntakeId} cycle {CycleId} failed ({FailureType}).", intake.IntakeId, cycleId, ex.GetType().Name);
            return (resultCode, counts.Freeze());
        }
        finally
        {
            await FinishAsync(intake, cycleId, client, lease, resultCode, counts.Freeze()).ConfigureAwait(false);
        }
    }

    /// <summary>Processes one message (section 5.5).</summary>
    /// <returns>Null to continue with the next message; a code to stop the cycle (lease lost, tenant limit, artifact quota).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Tenant limit on the reported size (over: coalesced audit, stop; the message stays on the server unclaimed).
    /// 2. Claim insert-first: Settled -> ensure the server mark only; Busy -> leave it; Attempts above three -> Refused POISON.
    /// 3. Size gate on the reported size -> Refused MESSAGE_TOO_LARGE without download.
    /// 4. Download through the counting stream (null: too large); content digest; duplicate content -> Skipped DUPLICATE_CONTENT (marked processed).
    /// 5. Parse (refusal -> Refused with the code, marked refused); filters (no match -> Skipped FILTERED, not marked).
    /// 6. Attachments: refused special parts and classifier refusals recorded (audited, at most 20 then a summary); accepted ones stored (quota -> release the claim, pause, stop).
    /// 7. Payload; commit Stored with the lease re-checked and the accepted audit written before commit; then the server mark.
    /// 8. An unexpected exception releases the claim (the next cycle retries it; the fourth attempt is poison) and continues with the next message.
    /// </remarks>
    private async Task<string?> ProcessMessageAsync(
        RunnerIntake intake, IMailboxClient client, long uidValidity, MailboxMessageRef message, string? moveFolder, AttachmentClassifier classifier,
        Func<CancellationToken, Task<bool>> leaseStillHeld, MutableCounts counts, CancellationToken cancellationToken)
    {
        if (!await _rateLimiter.TryConsumeAsync(intake.TenantId, message.SizeBytes, cancellationToken).ConfigureAwait(false))
        {
            await _audit.WriteCoalescedAsync(
                new IntakeAuditRecord(IntakeAuditEvents.RateLimited, intake.TenantId, intake.ProjectId, IntakeAuditEvents.Granted, "TENANT_LIMIT", new Dictionary<string, object?> { ["intakeId"] = intake.IntakeId }),
                "rate:" + intake.TenantId.ToString("N"), cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Intake {IntakeId}: tenant limit reached; remaining messages stay on the server.", intake.IntakeId);
            return "RATE_LIMITED";
        }

        var token = Guid.NewGuid();
        var key = new IntakeMessageKey(intake.TenantId, intake.ProjectId, intake.IntakeId, uidValidity, message.Uid, message.ProviderMessageId);
        var claim = await _messages.ClaimAsync(key, token, cancellationToken).ConfigureAwait(false);
        switch (claim.Kind)
        {
            case ClaimKind.Busy:
                return null;
            case ClaimKind.Settled:
                if (!claim.ServerMarked)
                {
                    await MarkAsync(intake, client, new UnmarkedMessage(claim.MessageId, message.Uid, message.ProviderMessageId, claim.State, null), moveFolder, leaseStillHeld, cancellationToken).ConfigureAwait(false);
                }

                return null;
        }

        if (claim.Attempts > IntakeLimits.MaxAttempts)
        {
            await RefuseAsync(intake, client, message, claim.MessageId, token, IntakeReasonCodes.Poison, null, null, moveFolder, leaseStillHeld, counts, cancellationToken).ConfigureAwait(false);
            return null;
        }

        try
        {
            if (message.SizeBytes > _options.MaxMessageBytes)
            {
                await RefuseAsync(intake, client, message, claim.MessageId, token, IntakeReasonCodes.MessageTooLarge, null, null, moveFolder, leaseStillHeld, counts, cancellationToken).ConfigureAwait(false);
                return null;
            }

            var raw = await client.FetchRawAsync(message, _options.MaxMessageBytes, cancellationToken).ConfigureAwait(false);
            if (raw is null)
            {
                await RefuseAsync(intake, client, message, claim.MessageId, token, IntakeReasonCodes.MessageTooLarge, null, null, moveFolder, leaseStillHeld, counts, cancellationToken).ConfigureAwait(false);
                return null;
            }

            var contentSha = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
            if (await _messages.HasStoredContentAsync(intake.IntakeId, contentSha, claim.MessageId, cancellationToken).ConfigureAwait(false))
            {
                if (await _messages.SettleAsync(claim.MessageId, token, intake.IntakeId, message.Uid, IntakeMessageStates.Skipped, IntakeReasonCodes.DuplicateContent, contentSha, null, raw.LongLength, message.ReceivedAt, cancellationToken).ConfigureAwait(false))
                {
                    counts.Skipped++;
                    await MarkAsync(intake, client, new UnmarkedMessage(claim.MessageId, message.Uid, message.ProviderMessageId, IntakeMessageStates.Skipped, IntakeReasonCodes.DuplicateContent), moveFolder, leaseStillHeld, cancellationToken).ConfigureAwait(false);
                }

                return null;
            }

            var parsed = await _parser.ParseAsync(raw, cancellationToken).ConfigureAwait(false);
            if (parsed.Mail is null)
            {
                await RefuseAsync(intake, client, message, claim.MessageId, token, parsed.RefusalCode ?? IntakeReasonCodes.ParseFailed, contentSha, null, moveFolder, leaseStillHeld, counts, cancellationToken).ConfigureAwait(false);
                return null;
            }

            var mail = parsed.Mail;
            var senderDomain = IntakePayloadBuilder.SenderDomain(mail.FromAddress);
            if (!IntakeFilter.Matches(intake.Settings, mail))
            {
                if (await _messages.SettleAsync(claim.MessageId, token, intake.IntakeId, message.Uid, IntakeMessageStates.Skipped, IntakeReasonCodes.Filtered, contentSha, senderDomain, raw.LongLength, message.ReceivedAt, cancellationToken).ConfigureAwait(false))
                {
                    counts.Skipped++;
                }

                return null;
            }

            var (stored, refused, quotaCode) = await StoreAttachmentsAsync(intake, claim.MessageId, mail, classifier, cancellationToken).ConfigureAwait(false);
            if (quotaCode is not null)
            {
                await _messages.AbandonClaimAsync(claim.MessageId, token, cancellationToken).ConfigureAwait(false);
                await PauseAsync(intake, IntakeReasonCodes.ArtifactQuota, cancellationToken).ConfigureAwait(false);
                return IntakeReasonCodes.ArtifactQuota;
            }

            await AuditRefusedAttachmentsAsync(intake, claim.MessageId, refused, cancellationToken).ConfigureAwait(false);
            var messageIdSha = IntakePayloadBuilder.Sha256Hex(mail.MessageIdHeader);
            var possibleDuplicate = messageIdSha is not null && await _messages.HasMessageIdHeaderAsync(intake.IntakeId, messageIdSha, claim.MessageId, cancellationToken).ConfigureAwait(false);
            var payload = IntakePayloadBuilder.Build(
                intake.IntakeId, claim.MessageId, mail, message.ReceivedAt, possibleDuplicate,
                IntakePayloadBuilder.ReadSenderAuthentication(mail.AuthenticationResults, _options.TrustedAuthServId),
                stored.Select(s => new PayloadAttachment(s.ArtifactId, s.FileName, s.ContentType, s.SizeBytes, s.Sha256)).ToList(),
                refused.Select(r => new PayloadRefusedAttachment(r.FileName, r.Reason, r.SizeBytes)).ToList());
            var commit = new StoredCommit(claim.MessageId, token, intake.IntakeId, message.Uid, contentSha, messageIdSha, mail.FromAddress, senderDomain, message.ReceivedAt, raw.LongLength, payload, stored, refused.Count);
            var committed = await _messages.CommitStoredAsync(
                commit,
                leaseStillHeld,
                ct => _audit.WriteAsync(
                    new IntakeAuditRecord(IntakeAuditEvents.MessageAccepted, intake.TenantId, intake.ProjectId, IntakeAuditEvents.Granted, null, new Dictionary<string, object?>
                    {
                        ["intakeId"] = intake.IntakeId,
                        ["messageId"] = claim.MessageId,
                        ["senderDomain"] = senderDomain,
                        ["attachmentsAccepted"] = stored.Count,
                        ["attachmentsRefused"] = refused.Count,
                        ["bytes"] = raw.LongLength,
                        ["contentSha256"] = contentSha,
                    }),
                    required: true,
                    ct),
                cancellationToken).ConfigureAwait(false);
            if (!committed)
            {
                _logger.LogWarning("Intake {IntakeId}: message {MessageId} was not committed (lease lost or claim superseded); the cycle stops.", intake.IntakeId, claim.MessageId);
                return "LEASE_LOST";
            }

            counts.Stored++;
            _logger.LogInformation(
                "Intake {IntakeId}: message {MessageId} stored from {SenderDomain} with {Accepted} attachment(s) accepted and {Refused} refused.",
                intake.IntakeId, claim.MessageId, senderDomain ?? "unknown", stored.Count, refused.Count);
            await MarkAsync(intake, client, new UnmarkedMessage(claim.MessageId, message.Uid, message.ProviderMessageId, IntakeMessageStates.Stored, null), moveFolder, leaseStillHeld, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (MailboxException)
        {
            await ReleaseQuietlyAsync(claim.MessageId, token).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("Intake {IntakeId}: message {MessageId} failed attempt {Attempt} ({FailureType}); it is retried next cycle.", intake.IntakeId, claim.MessageId, claim.Attempts, ex.GetType().Name);
            await ReleaseQuietlyAsync(claim.MessageId, token).ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>Classifies and stores attachments.</summary>
    /// <returns>The stored rows, the refused list and a quota code when the artifact store refused for quota.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Special parts refused by the parser are listed first (EI-C28).
    /// 2. Each attachment: sanitise the name; over-cap (no bytes) -> ATTACHMENT_TOO_LARGE; classify; the 21st accepted -> TOO_MANY_ATTACHMENTS.
    /// 3. Accepted: write to the artifact store (owned by the message); a quota code stops everything; any other refusal records STORE_FAILED.
    /// </remarks>
    private async Task<(List<StoredAttachmentRow> Stored, List<PayloadRefusedAttachment> Refused, string? QuotaCode)> StoreAttachmentsAsync(
        RunnerIntake intake, Guid messageId, ParsedMail mail, AttachmentClassifier classifier, CancellationToken cancellationToken)
    {
        var stored = new List<StoredAttachmentRow>();
        var refused = new List<PayloadRefusedAttachment>();
        var index = 0;
        foreach (var part in mail.RefusedParts)
        {
            index++;
            refused.Add(new PayloadRefusedAttachment(AttachmentFileName.Sanitize(part.FileName, index, null), part.Code, part.SizeBytes));
        }

        foreach (var attachment in mail.Attachments)
        {
            index++;
            if (attachment.Content is null)
            {
                refused.Add(new PayloadRefusedAttachment(AttachmentFileName.Sanitize(attachment.FileName, index, null), AttachmentRefusalCodes.AttachmentTooLarge, attachment.SizeBytes));
                continue;
            }

            var classification = classifier.Classify(attachment.Content, attachment.FileName, attachment.DeclaredContentType);
            var name = AttachmentFileName.Sanitize(attachment.FileName, index, AttachmentClassifier.ExtensionFor(classification.Kind));
            if (!classification.Accepted)
            {
                refused.Add(new PayloadRefusedAttachment(name, classification.RefusalCode!, attachment.SizeBytes));
                continue;
            }

            if (stored.Count >= IntakeLimits.MaxAcceptedAttachments)
            {
                refused.Add(new PayloadRefusedAttachment(name, AttachmentRefusalCodes.TooManyAttachments, attachment.SizeBytes));
                continue;
            }

            var written = await _artifacts.WriteAsync(intake.TenantId, intake.ProjectId, messageId, classification.CanonicalContentType!, attachment.Content, cancellationToken).ConfigureAwait(false);
            if (written.ArtifactId is not { } artifactId)
            {
                if (written.UnavailableCode is { } code && code.Contains("QUOTA", StringComparison.OrdinalIgnoreCase))
                {
                    return (stored, refused, code);
                }

                refused.Add(new PayloadRefusedAttachment(name, AttachmentRefusalCodes.StoreFailed, attachment.SizeBytes));
                continue;
            }

            stored.Add(new StoredAttachmentRow(artifactId, name, classification.CanonicalContentType!, attachment.Content.LongLength, Convert.ToHexString(SHA256.HashData(attachment.Content)).ToLowerInvariant()));
        }

        return (stored, refused, null);
    }

    /// <summary>Audits refused attachments: at most 20 events per message, then one summary (EI-C43). Extension only, never the filename.</summary>
    private async Task AuditRefusedAttachmentsAsync(RunnerIntake intake, Guid messageId, IReadOnlyList<PayloadRefusedAttachment> refused, CancellationToken cancellationToken)
    {
        for (var i = 0; i < refused.Count; i++)
        {
            var r = refused[i];
            var summary = i == IntakeLimits.MaxAcceptedAttachments;
            await _audit.WriteAsync(
                new IntakeAuditRecord(IntakeAuditEvents.AttachmentRefused, intake.TenantId, intake.ProjectId, IntakeAuditEvents.Denied, summary ? "MORE_REFUSED" : r.Reason, new Dictionary<string, object?>
                {
                    ["messageId"] = messageId,
                    ["reason"] = summary ? "MORE_REFUSED" : r.Reason,
                    ["extension"] = summary ? null : AttachmentFileName.ExtensionOf(r.FileName),
                    ["sizeBytes"] = summary ? refused.Count - i : r.SizeBytes,
                }),
                required: false,
                cancellationToken).ConfigureAwait(false);
            if (summary)
            {
                break;
            }
        }
    }

    /// <summary>Settles a message as Refused, audits it and marks it $SwyftRefused.</summary>
    private async Task RefuseAsync(
        RunnerIntake intake, IMailboxClient client, MailboxMessageRef message, Guid messageId, Guid token, string reason, string? contentSha, string? senderDomain, string? moveFolder,
        Func<CancellationToken, Task<bool>> leaseStillHeld, MutableCounts counts, CancellationToken cancellationToken)
    {
        if (!await _messages.SettleAsync(messageId, token, intake.IntakeId, message.Uid, IntakeMessageStates.Refused, reason, contentSha, senderDomain, message.SizeBytes, message.ReceivedAt, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        counts.Refused++;
        await _audit.WriteAsync(
            new IntakeAuditRecord(IntakeAuditEvents.MessageRefused, intake.TenantId, intake.ProjectId, IntakeAuditEvents.Denied, reason, new Dictionary<string, object?>
            {
                ["intakeId"] = intake.IntakeId,
                ["messageId"] = messageId,
                ["senderDomain"] = senderDomain,
                ["reason"] = reason,
            }),
            required: false,
            cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Intake {IntakeId}: message {MessageId} refused with {Reason}.", intake.IntakeId, messageId, reason);
        await MarkAsync(intake, client, new UnmarkedMessage(messageId, message.Uid, message.ProviderMessageId, IntakeMessageStates.Refused, reason), moveFolder, leaseStillHeld, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Retries outstanding server marks of this UIDVALIDITY.</summary>
    /// <returns>False when the lease was lost.</returns>
    private async Task<bool> RetryMarksAsync(RunnerIntake intake, IMailboxClient client, long uidValidity, string? moveFolder, Func<CancellationToken, Task<bool>> leaseStillHeld, CancellationToken cancellationToken)
    {
        var pending = await _messages.ListUnmarkedAsync(intake.IntakeId, uidValidity, 100, cancellationToken).ConfigureAwait(false);
        foreach (var row in pending)
        {
            if (!await MarkAsync(intake, client, row, moveFolder, leaseStillHeld, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Marks one settled message on the server (EI-C32): FILTERED rows are never marked; Refused rows get $SwyftRefused and are never moved.</summary>
    /// <returns>False when the lease was lost before the mark.</returns>
    /// <remarks>Steps: lease check; keyword then optional move; record the mark; a mailbox failure leaves the mark for the next cycle.</remarks>
    private async Task<bool> MarkAsync(RunnerIntake intake, IMailboxClient client, UnmarkedMessage row, string? moveFolder, Func<CancellationToken, Task<bool>> leaseStillHeld, CancellationToken cancellationToken)
    {
        if (row.Reason == IntakeReasonCodes.Filtered)
        {
            return true;
        }

        if (!await leaseStillHeld(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var kind = row.State == IntakeMessageStates.Refused ? MailboxMarkKind.Refused : MailboxMarkKind.Processed;
        try
        {
            await client.MarkAsync(new MailboxMessageRef(row.Uid, row.ProviderMessageId, 0, null), kind, kind == MailboxMarkKind.Processed ? moveFolder : null, cancellationToken).ConfigureAwait(false);
            await _messages.MarkServerDoneAsync(row.MessageId, cancellationToken).ConfigureAwait(false);
        }
        catch (MailboxException ex)
        {
            _logger.LogWarning("Intake {IntakeId}: the server mark of message {MessageId} failed with {Code}; retried next cycle.", intake.IntakeId, row.MessageId, ex.Code);
        }

        return true;
    }

    /// <summary>Pauses the intake and audits intake.paused (system, with the reason).</summary>
    private async Task PauseAsync(RunnerIntake intake, string reason, CancellationToken cancellationToken)
    {
        if (await _intakes.PauseAsync(intake.TenantId, intake.IntakeId, reason, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning("Intake {IntakeId} paused with {Reason}.", intake.IntakeId, reason);
            await _audit.WriteAsync(
                new IntakeAuditRecord(IntakeAuditEvents.Paused, intake.TenantId, intake.ProjectId, IntakeAuditEvents.Granted, reason, new Dictionary<string, object?> { ["intakeId"] = intake.IntakeId, ["reason"] = reason }),
                required: false,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The finally block of a cycle: close the client, revoke the lease, finish the row, failure streak, audit.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Dispose the mailbox client (best effort).
    /// 2. Dispose the credential lease: this revokes it at the Broker (EI-C13), on every path.
    /// 3. Finish the cycle row and record the streak (OK or a lease-loss or limit stop resets it; anything else counts); three failures in a row pause the intake.
    /// 4. Audit intake.cycle.completed (best effort).
    /// </remarks>
    private async Task FinishAsync(RunnerIntake intake, Guid cycleId, IMailboxClient? client, IIntakeCredentialLease? lease, string resultCode, IntakeCycleCounts counts)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        if (client is not null)
        {
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Intake {IntakeId}: closing the mailbox raised {FailureType}.", intake.IntakeId, ex.GetType().Name);
            }
        }

        if (lease is not null)
        {
            try
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Intake {IntakeId}: revoking the cycle lease raised {FailureType}; the Broker TTL is the backstop.", intake.IntakeId, ex.GetType().Name);
            }
        }

        try
        {
            await _intakes.FinishCycleAsync(cycleId, resultCode, counts, budget.Token).ConfigureAwait(false);
            var failed = resultCode is not ("OK" or "LEASE_LOST" or "RATE_LIMITED" or "CANCELLED" or IntakeReasonCodes.ArtifactQuota or MailboxErrorCodes.KeywordsNotSupported);
            var streak = await _intakes.RecordCycleOutcomeAsync(intake.IntakeId, failed, budget.Token).ConfigureAwait(false);
            if (failed && streak >= PauseAfterFailures)
            {
                await PauseAsync(intake, resultCode, budget.Token).ConfigureAwait(false);
            }

            await _audit.WriteAsync(
                new IntakeAuditRecord(IntakeAuditEvents.CycleCompleted, intake.TenantId, intake.ProjectId, resultCode == "OK" ? IntakeAuditEvents.Granted : IntakeAuditEvents.Error, resultCode == "OK" ? null : resultCode, new Dictionary<string, object?>
                {
                    ["intakeId"] = intake.IntakeId,
                    ["intakeCycleId"] = cycleId,
                    ["listed"] = counts.Listed,
                    ["stored"] = counts.Stored,
                    ["refused"] = counts.Refused,
                    ["skipped"] = counts.Skipped,
                    ["resultCode"] = resultCode,
                }),
                required: false,
                budget.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("Intake {IntakeId}: finishing cycle {CycleId} failed ({FailureType}).", intake.IntakeId, cycleId, ex.GetType().Name);
        }
    }

    /// <summary>Releases a claim without throwing.</summary>
    private async Task ReleaseQuietlyAsync(Guid messageId, Guid token)
    {
        try
        {
            await _messages.ReleaseClaimAsync(messageId, token, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Releasing the claim of message {MessageId} raised {FailureType}; it is taken over after five minutes.", messageId, ex.GetType().Name);
        }
    }

    /// <summary>Counts during a cycle.</summary>
    private sealed class MutableCounts
    {
        public int Listed { get; set; }

        public int Stored { get; set; }

        public int Refused { get; set; }

        public int Skipped { get; set; }

        public IntakeCycleCounts Freeze() => new(Listed, Stored, Refused, Skipped);
    }
}
