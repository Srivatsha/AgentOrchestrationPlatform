// File: IntakeCodes.cs
// The fixed vocabulary of email intake (build-email-intake; threat model docs/architecture/threat-models/email-intake.md): message states, refusal and skip
// reason codes, attachment refusal codes, intake statuses, target kinds, processed actions, the server keywords and the limits every control refers to.
// Everything here is a constant: a code is what a log line, an audit record, a database row and the Console show; never free text from a mail server or a sender.

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>The states of one intake message row (intake.Messages.State; EI-C29, EI-C30, EI-C36).</summary>
public static class IntakeMessageStates
{
    /// <summary>A Runner claimed the message (insert-first) and is processing it under a claim token.</summary>
    public const string Claimed = "Claimed";

    /// <summary>The message and its attachments are stored; the dispatcher has not yet created the queue item or run.</summary>
    public const string Stored = "Stored";

    /// <summary>The dispatcher created the queue item or started the run.</summary>
    public const string Delivered = "Delivered";

    /// <summary>The message was refused (too large, too deep, parse failed, poison); nothing was created.</summary>
    public const string Refused = "Refused";

    /// <summary>The message was skipped (filtered out, or a duplicate by content).</summary>
    public const string Skipped = "Skipped";

    /// <summary>The dispatcher could not deliver (target gone, project mismatch, permission revoked); the intake was paused.</summary>
    public const string Failed = "Failed";

    /// <summary>True for a state that is final for the Runner (only the server mark may still be outstanding).</summary>
    /// <param name="state">The state.</param>
    /// <returns>True for Stored, Delivered, Refused, Skipped and Failed.</returns>
    public static bool IsSettled(string state) => state is Stored or Delivered or Refused or Skipped or Failed;
}

/// <summary>Message-level reason codes (refusals and skips; EI-C18, EI-C31, EI-C35, EI-C47).</summary>
public static class IntakeReasonCodes
{
    /// <summary>The message is larger than the intake's MaxMessageBytes.</summary>
    public const string MessageTooLarge = "MESSAGE_TOO_LARGE";

    /// <summary>MIME nesting deeper than the cap.</summary>
    public const string MimeTooDeep = "MIME_TOO_DEEP";

    /// <summary>More MIME parts than the cap.</summary>
    public const string MimeTooManyParts = "MIME_TOO_MANY_PARTS";

    /// <summary>Too many headers, or headers too large.</summary>
    public const string HeadersTooLarge = "HEADERS_TOO_LARGE";

    /// <summary>The MIME parser refused the message or ran out of its deadline.</summary>
    public const string ParseFailed = "PARSE_FAILED";

    /// <summary>The message failed more than three attempts.</summary>
    public const string Poison = "POISON";

    /// <summary>The message did not pass the intake's filters (convenience only, EI-C20).</summary>
    public const string Filtered = "FILTERED";

    /// <summary>Another message of the same intake had the same raw content (EI-C31).</summary>
    public const string DuplicateContent = "DUPLICATE_CONTENT";

    /// <summary>The dispatcher found the target queue or workflow gone.</summary>
    public const string TargetGone = "TARGET_GONE";

    /// <summary>The target is no longer in the intake's project.</summary>
    public const string TargetProjectMismatch = "TARGET_PROJECT_MISMATCH";

    /// <summary>The dispatcher's service account lost its permission.</summary>
    public const string PermissionRevoked = "PERMISSION_REVOKED";

    /// <summary>The intake's connection is no longer Active.</summary>
    public const string ConnectionNotActive = "CONNECTION_NOT_ACTIVE";

    /// <summary>The intake's project has no approved link to the mailbox connection (build-project-connections): create and start are refused 409, and a cycle pauses with this reason.</summary>
    public const string ProjectNotLinked = "PROJECT_NOT_LINKED";

    /// <summary>The intake's login is not in the vault yet (build-project-connections R3-B5): the Broker passed every policy check and the vault says the entry does not exist. A cycle pauses with this reason; a vault team stores the login and a person restarts the intake.</summary>
    public const string LoginNotInVault = "LOGIN_NOT_IN_VAULT";

    /// <summary>The intake is not running.</summary>
    public const string IntakeNotRunning = "INTAKE_NOT_RUNNING";

    /// <summary>The tenant's artifact quota was exceeded.</summary>
    public const string ArtifactQuota = "ARTIFACT_QUOTA";
}

/// <summary>Attachment-level refusal codes (EI-C22..EI-C28). An attachment refusal never refuses the message.</summary>
public static class AttachmentRefusalCodes
{
    /// <summary>The sniffed kind is not on the allow-list.</summary>
    public const string TypeNotAllowed = "TYPE_NOT_ALLOWED";

    /// <summary>The sniffed kind, extension and declared type disagree.</summary>
    public const string TypeMismatch = "TYPE_MISMATCH";

    /// <summary>The attachment is larger than the per-attachment cap.</summary>
    public const string AttachmentTooLarge = "ATTACHMENT_TOO_LARGE";

    /// <summary>More accepted attachments than the per-message cap.</summary>
    public const string TooManyAttachments = "TOO_MANY_ATTACHMENTS";

    /// <summary>An XLSX workbook carrying a VBA project.</summary>
    public const string MacroWorkbook = "MACRO_WORKBOOK";

    /// <summary>An XLSX archive that failed the central-directory inspection.</summary>
    public const string ArchiveRefused = "ARCHIVE_REFUSED";

    /// <summary>A calendar part.</summary>
    public const string CalendarIgnored = "CALENDAR_IGNORED";

    /// <summary>A TNEF (winmail.dat) part.</summary>
    public const string TnefNotSupported = "TNEF_NOT_SUPPORTED";

    /// <summary>An embedded message/rfc822 part.</summary>
    public const string EmbeddedMessage = "EMBEDDED_MESSAGE";

    /// <summary>A signed or encrypted part.</summary>
    public const string SmimeNotSupported = "SMIME_NOT_SUPPORTED";

    /// <summary>The artifact store refused the write.</summary>
    public const string StoreFailed = "STORE_FAILED";
}

/// <summary>The statuses of an intake (intake.Intakes.Status).</summary>
public static class IntakeStatuses
{
    /// <summary>Created, never started or stopped by a person.</summary>
    public const string Stopped = "Stopped";

    /// <summary>Polling.</summary>
    public const string Running = "Running";

    /// <summary>Stopped by the system with a reason (connection not active, repeated failures, dispatcher failure).</summary>
    public const string Paused = "Paused";
}

/// <summary>What an intake creates for each message.</summary>
public static class IntakeTargetKinds
{
    /// <summary>A queue item in a queue of the intake's project.</summary>
    public const string Queue = "Queue";

    /// <summary>A run of a promoted workflow of the intake's project.</summary>
    public const string Workflow = "Workflow";
}

/// <summary>What the Runner does on the mail server after a message is stored.</summary>
public static class IntakeProcessedActions
{
    /// <summary>Set the $SwyftProcessed keyword (needs a server that accepts custom keywords).</summary>
    public const string Keyword = "Keyword";

    /// <summary>Set the keyword, then move the message to the processed folder.</summary>
    public const string Move = "Move";
}

/// <summary>The mailbox protocols of the mailbox connection type.</summary>
public static class MailboxProtocols
{
    /// <summary>IMAP over TLS (implicit or STARTTLS).</summary>
    public const string Imap = "imap";

    /// <summary>Microsoft Graph (Exchange Online). Off by default (EmailIntake:Graph:Enabled).</summary>
    public const string Graph = "graph";
}

/// <summary>The IMAP security modes (no plaintext mode exists; EI-C01, EI-C09).</summary>
public static class MailboxSecurityModes
{
    /// <summary>TLS from the first byte (port 993).</summary>
    public const string ImplicitTls = "implicitTls";

    /// <summary>STARTTLS required before authentication (port 143).</summary>
    public const string StartTls = "startTls";

    /// <summary>No transport security (SMTP send only, port 25, and only when the environment is Development; build-send-email-step).</summary>
    public const string None = "none";
}

/// <summary>The server keywords the Runner sets (EI-C32).</summary>
public static class IntakeKeywords
{
    /// <summary>Set on a stored message.</summary>
    public const string Processed = "$SwyftProcessed";

    /// <summary>Set on a refused message.</summary>
    public const string Refused = "$SwyftRefused";
}

/// <summary>The fixed limits of email intake (threat model sections 5.4, 5.5 and 6).</summary>
public static class IntakeLimits
{
    /// <summary>Default maximum raw message size (25 MiB).</summary>
    public const long DefaultMaxMessageBytes = 25L * 1024 * 1024;

    /// <summary>Maximum accepted attachment size (15 MiB, under the 16 MiB artifact cap; EI-C25).</summary>
    public const long MaxAttachmentBytes = 15L * 1024 * 1024;

    /// <summary>Maximum accepted attachments per message (EI-C25).</summary>
    public const int MaxAcceptedAttachments = 20;

    /// <summary>Maximum MIME nesting depth (EI-C18).</summary>
    public const int MaxMimeDepth = 8;

    /// <summary>Maximum MIME parts (EI-C18).</summary>
    public const int MaxMimeParts = 100;

    /// <summary>Maximum header count per entity (EI-C18).</summary>
    public const int MaxHeaders = 500;

    /// <summary>Maximum total header bytes of the top-level entity (EI-C18).</summary>
    public const int MaxHeaderBytes = 256 * 1024;

    /// <summary>Maximum bytes of one header (EI-C18).</summary>
    public const int MaxSingleHeaderBytes = 16 * 1024;

    /// <summary>Maximum subject characters kept (EI-C19).</summary>
    public const int MaxSubjectChars = 500;

    /// <summary>Maximum body characters kept (EI-C19).</summary>
    public const int MaxBodyChars = 32_000;

    /// <summary>Maximum raw text part bytes read (EI-C19).</summary>
    public const int MaxTextPartBytes = 1024 * 1024;

    /// <summary>Default messages per cycle (EI-C41).</summary>
    public const int DefaultMaxMessagesPerCycle = 50;

    /// <summary>Poll interval floor in seconds (EI-C42).</summary>
    public const int PollIntervalFloorSeconds = 60;

    /// <summary>Default poll interval in seconds (EI-C42).</summary>
    public const int DefaultPollIntervalSeconds = 120;

    /// <summary>A claim older than this may be taken over (EI-C29, EI-C34).</summary>
    public static readonly TimeSpan StaleClaimAge = TimeSpan.FromMinutes(5);

    /// <summary>Attempts after which a message is poison (EI-C35).</summary>
    public const int MaxAttempts = 3;

    /// <summary>Maximum folders listed by Test or Discover (threat model 5.2).</summary>
    public const int MaxFolders = 200;

    /// <summary>The per-message parse deadline (EI-C47).</summary>
    public static readonly TimeSpan ParseDeadline = TimeSpan.FromSeconds(30);
}
