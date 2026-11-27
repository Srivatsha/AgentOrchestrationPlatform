/**
 * File: intakeModel.ts
 * Added 2026-11-20 (build-email-intake). The pure logic behind the Email intake screens, with no React and no I/O: the form's
 * values and checks (the server's own rules, so a refusal is rare and never a surprise), the mapping of form values to the
 * write body and back, and the plain words for every state, reason code, status and server refusal code. The server sends only
 * stable CODES (never mail content); this file says in plain language what each means and what to do. Filters are worded as a
 * convenience, never as security (threat model control EI-C20).
 */
import { ApiError } from '@/shared/api/errors';
import type { IntakeMessageState, IntakeMessageView, IntakeStatus, IntakeView, IntakeWriteInput } from '@/shared/api/IIntakeClient';

/** The one sentence for an intake whose project has no approved link to its mailbox connection (build-project-connections): shown on create, start and as the paused reason. */
export const PROJECT_NOT_LINKED_MESSAGE = "This project is not linked to this mailbox connection (or its login was replaced). A project admin can link it on the connection's Projects tab.";

/** The attachment kinds an intake may allow, in display order, with plain labels. */
export const ATTACHMENT_KINDS: readonly { key: string; label: string }[] = [
  { key: 'pdf', label: 'PDF' },
  { key: 'png', label: 'PNG image' },
  { key: 'jpeg', label: 'JPEG image' },
  { key: 'tiff', label: 'TIFF image' },
  { key: 'csv', label: 'CSV' },
  { key: 'xlsx', label: 'XLSX workbook' },
];

/** The poll interval bounds in seconds (the platform never polls faster than every 60 seconds). */
export const POLL_MIN = 60;
export const POLL_MAX = 86_400;

/** The sentence under the filters: they narrow what is read, they do not protect anything. */
export const FILTER_NOTE =
  'Filters are a convenience to skip mail you do not want. They are not security: a sender address can be forged. Every message that gets through is still treated as untrusted content, and attachments are always checked against the allow-list and size limits.';

/** The form values of an intake (all text, so the form can hold a half-typed value). */
export interface IntakeFormValues {
  name: string;
  folder: string;
  processedAction: 'Keyword' | 'Move';
  moveFolder: string;
  fromFilter: string;
  subjectContains: string;
  hasAttachment: boolean;
  pollIntervalSeconds: string;
  maxMessagesPerCycle: string;
  allowedKinds: string[];
  targetKind: 'Queue' | 'Workflow';
  targetQueueId: string;
  targetWorkflowId: string;
}

/** The starting values of a new intake: the INBOX, keyword marking, every allowed kind, a poll every 120 seconds. */
export function emptyIntakeForm(): IntakeFormValues {
  return {
    name: '',
    folder: 'INBOX',
    processedAction: 'Keyword',
    moveFolder: '',
    fromFilter: '',
    subjectContains: '',
    hasAttachment: false,
    pollIntervalSeconds: '120',
    maxMessagesPerCycle: '50',
    allowedKinds: ATTACHMENT_KINDS.map((k) => k.key),
    targetKind: 'Queue',
    targetQueueId: '',
    targetWorkflowId: '',
  };
}

/**
 * Form values of a stored intake.
 * @param i The intake.
 * @returns The values (nulls become empty text).
 */
export function formFromIntake(i: IntakeView): IntakeFormValues {
  return {
    name: i.name,
    folder: i.folder,
    processedAction: i.processedAction,
    moveFolder: i.moveFolder ?? '',
    fromFilter: i.fromFilter ?? '',
    subjectContains: i.subjectContains ?? '',
    hasAttachment: i.hasAttachment,
    pollIntervalSeconds: String(i.pollIntervalSeconds),
    maxMessagesPerCycle: String(i.maxMessagesPerCycle),
    allowedKinds: [...i.allowedKinds],
    targetKind: i.targetKind,
    targetQueueId: i.targetKind === 'Queue' ? i.targetId : '',
    targetWorkflowId: i.targetKind === 'Workflow' ? i.targetId : '',
  };
}

/**
 * Checks the form with the server's own rules.
 * @param v The values.
 * @returns A sentence per field that is wrong (empty when fine), keyed by field name.
 * @remarks Steps: a name of 1 to 200 characters; a folder with no leading or trailing space and no * or %; Move needs a different move folder; a from filter is an address or @domain; a poll interval of 60 to 86,400 seconds; 1 to 50 messages per cycle; at least one attachment kind; a target chosen.
 */
export function validateIntakeForm(v: IntakeFormValues): Record<string, string> {
  const p: Record<string, string> = {};
  const name = v.name.trim();
  if (name === '' || name.length > 200) p.name = 'Give the intake a name of up to 200 characters.';
  const folderBad = (f: string) => f === '' || f.length > 255 || f !== f.trim() || /[*%]/.test(f) || [...f].some((c) => c.charCodeAt(0) < 32);
  if (folderBad(v.folder)) p.folder = 'Enter the folder to watch, such as INBOX. No leading or trailing spaces, and no * or %.';
  if (v.processedAction === 'Move' && (folderBad(v.moveFolder) || v.moveFolder === v.folder)) p.moveFolder = 'Enter a folder to move handled messages to. It must be a different folder from the one being watched.';
  const from = v.fromFilter.trim();
  if (from !== '') {
    const at = from.indexOf('@');
    if (from.length < 3 || from.length > 254 || /\s/.test(from) || at < 0 || at !== from.lastIndexOf('@') || at === from.length - 1 || !from.slice(at + 1).includes('.')) p.fromFilter = 'Use a full address such as ap@supplier.example, or a whole domain such as @supplier.example.';
  }
  const subject = v.subjectContains.trim();
  if (subject.length > 200) p.subjectContains = 'The subject text can be at most 200 characters.';
  const poll = Number(v.pollIntervalSeconds.trim());
  if (!Number.isInteger(poll) || poll < POLL_MIN || poll > POLL_MAX) p.pollIntervalSeconds = `The poll interval must be a whole number of seconds from ${POLL_MIN} to ${POLL_MAX.toLocaleString()}. The platform never checks a mailbox more often than once a minute.`;
  const max = Number(v.maxMessagesPerCycle.trim());
  if (!Number.isInteger(max) || max < 1 || max > 50) p.maxMessagesPerCycle = 'Messages per check must be a whole number from 1 to 50.';
  if (v.allowedKinds.length === 0) p.allowedKinds = 'Allow at least one kind of attachment.';
  if (v.targetKind === 'Queue' && v.targetQueueId === '') p.targetQueueId = 'Choose the queue that receives each message.';
  if (v.targetKind === 'Workflow' && v.targetWorkflowId === '') p.targetWorkflowId = 'Choose the workflow to start for each message.';
  return p;
}

/**
 * Builds the write body.
 * @param v The checked values.
 * @param connectionId The mailbox connection this intake reads.
 * @returns The body: only the chosen target's id is sent, and a move folder only with Move.
 */
export function toIntakeInput(v: IntakeFormValues, connectionId: string): IntakeWriteInput {
  return {
    name: v.name.trim(),
    connectionId,
    folder: v.folder,
    processedAction: v.processedAction,
    moveFolder: v.processedAction === 'Move' ? v.moveFolder : null,
    fromFilter: v.fromFilter.trim() === '' ? null : v.fromFilter.trim(),
    subjectContains: v.subjectContains.trim() === '' ? null : v.subjectContains.trim(),
    hasAttachment: v.hasAttachment,
    pollIntervalSeconds: Number(v.pollIntervalSeconds.trim()),
    maxMessagesPerCycle: Number(v.maxMessagesPerCycle.trim()),
    allowedKinds: v.allowedKinds,
    targetKind: v.targetKind,
    targetQueueId: v.targetKind === 'Queue' ? v.targetQueueId : null,
    targetWorkflowId: v.targetKind === 'Workflow' ? v.targetWorkflowId : null,
  };
}

/** Plain words for the intake statuses. */
export const STATUS_WORDS: Record<IntakeStatus, string> = {
  Stopped: 'Stopped: not reading the mailbox',
  Running: 'Running: reading the mailbox',
  Paused: 'Paused by the platform',
};

/** Plain words for why the platform paused an intake (a stable code on the intake). */
const PAUSED_WORDS: Record<string, string> = {
  PROJECT_NOT_LINKED: PROJECT_NOT_LINKED_MESSAGE,
  CONNECTION_NOT_ACTIVE: 'The mailbox connection is no longer active. Get a new revision approved, then start the intake again.',
  TARGET_GONE: 'The queue or workflow this intake feeds no longer exists. Edit the intake to choose another target, then start it again.',
  TARGET_PROJECT_MISMATCH: 'The queue or workflow is no longer in this intake\'s project. Edit the intake to choose a target in this project.',
  PERMISSION_REVOKED: 'The intake service account lost the permission it needs to deliver messages. Ask an Admin to check its permissions, then start the intake again.',
  NO_PROMOTED_VERSION: 'The workflow has no promoted version to run. Promote a version, then start the intake again.',
  REPEATED_FAILURES: 'Several checks in a row failed. Open the recent messages and the connection test for the cause, then start the intake again.',
  DISPATCHER_FAILURE: 'The platform could not deliver a message. Start the intake again; if it pauses again, ask the platform team.',
  ARTIFACT_QUOTA: 'The storage limit for attachments was reached. Messages stay on the mail server. Free up storage or ask an Admin to raise the limit, then start the intake again.',
  KEYWORDS_NOT_SUPPORTED: 'The watched folder does not accept custom keywords. Edit the intake to move handled messages to a folder instead, then start it again.',
  HOST_MISMATCH: 'The mail server contacted was not the one the login was approved for, so nothing connected. Check the connection\'s details, then start the intake again.',
  HOST_NOT_LISTED: 'The login is not approved for this mail server. A login goes only to the server of the connection a second person approved. Get the connection revision approved, then start the intake again.',
  AUTH_FAILED: 'The mail server refused the login several times. Check the login in the vault, then start the intake again.',
  CONNECT_FAILED: 'The mail server could not be reached several times. Check the server and port, then start the intake again.',
  TLS_FAILED: 'The secure connection to the mail server failed several times. Check the certificate and the security setting, then start the intake again.',
  TIMEOUT: 'The mail server did not answer in time, several times. Start the intake again when it is reachable.',
  LOGIN_NOT_IN_VAULT: 'The mailbox login is not in the vault yet. Ask your vault team to store it, then start the intake again.',
  LEASE_UNAVAILABLE: 'The mailbox login could not be fetched from the vault several times. An Admin can see the reason in the audit. Then start the intake again.',
  FOLDER_NOT_FOUND: 'The watched folder was not found on the server. Edit the intake to choose an existing folder, then start it again.',
  CYCLE_FAILED: 'Several checks in a row ended with an unexpected error. Open the recent messages and the connection test for the cause, then start the intake again.',
};

/**
 * Words the reason an intake is paused.
 * @param code The intake's `pausedReason`.
 * @returns A sentence; an unknown code gets a neutral one.
 */
export function describePausedReason(code: string | null): string {
  if (!code) return 'The platform paused this intake. Open the recent messages for the cause, then start it again.';
  return PAUSED_WORDS[code] ?? 'The platform paused this intake. Open the recent messages for the cause, then start it again.';
}

/** Plain words for the states of a message row. */
export const MESSAGE_STATE_WORDS: Record<IntakeMessageState, string> = {
  Claimed: 'Being read',
  Stored: 'Stored, waiting to be delivered',
  Delivered: 'Delivered',
  Refused: 'Refused',
  Skipped: 'Skipped',
  Failed: 'Could not be delivered',
};

/** Plain words for the reason codes of a message (refusals, skips and delivery failures). */
const REASON_WORDS: Record<string, string> = {
  PROJECT_NOT_LINKED: PROJECT_NOT_LINKED_MESSAGE,
  MESSAGE_TOO_LARGE: 'The message is larger than the size limit.',
  MIME_TOO_DEEP: 'The message is nested too deeply to read safely.',
  MIME_TOO_MANY_PARTS: 'The message has too many parts to read safely.',
  HEADERS_TOO_LARGE: 'The message headers are too large.',
  PARSE_FAILED: 'The message could not be read safely.',
  POISON: 'The message failed three times, so it was set aside.',
  FILTERED: 'The message did not match the intake\'s filters.',
  DUPLICATE_CONTENT: 'The same message content was already received.',
  TARGET_GONE: 'The queue or workflow no longer exists.',
  TARGET_PROJECT_MISMATCH: 'The target is no longer in this project.',
  PERMISSION_REVOKED: 'The intake service account lost its permission.',
  CONNECTION_NOT_ACTIVE: 'The mailbox connection is not active.',
  INTAKE_NOT_RUNNING: 'The intake was not running.',
  ARTIFACT_QUOTA: 'The storage limit for attachments was reached.',
  NO_PROMOTED_VERSION: 'The workflow has no promoted version.',
  RUN_QUOTA: 'Waiting: the tenant is at its run limit. The message is delivered when a run finishes.',
  DISPATCH_RETRY: 'Waiting: delivery will be tried again shortly.',
  TENANT_LIMIT: 'Held back by the tenant rate limit. The message stays on the mail server.',
};

/**
 * Words a message's reason code.
 * @param code The message's `reasonCode`.
 * @returns A sentence, an em dash for none, or a neutral sentence for an unknown code.
 */
export function describeReason(code: string | null): string {
  if (!code) return '—';
  return REASON_WORDS[code] ?? 'See the audit trail for the reason.';
}

/** Plain words for the cycle result codes. */
const CYCLE_WORDS: Record<string, string> = {
  OK: 'Finished',
  AUTH_FAILED: 'The server refused the login',
  CONNECT_FAILED: 'Could not connect',
  TLS_FAILED: 'The secure connection failed',
  TIMEOUT: 'The server did not answer in time',
  HOST_NOT_LISTED: 'The login is not approved for this server',
  LOGIN_NOT_IN_VAULT: 'The mailbox login is not in the vault yet',
  LEASE_UNAVAILABLE: 'The login could not be fetched from the vault',
  FOLDER_NOT_FOUND: 'The folder was not found',
  THROTTLED: 'The server asked the platform to slow down',
  RATE_LIMITED: 'Held back by the rate limit',
  HOST_MISMATCH: 'The server was not the one the login was approved for, so nothing connected',
  KEYWORDS_NOT_SUPPORTED: 'The folder does not accept custom keywords',
  ARTIFACT_QUOTA: 'The storage limit for attachments was reached',
  LEASE_LOST: 'The check was handed over to another Runner',
  CYCLE_FAILED: 'Ended with an unexpected error',
  CANCELLED: 'Stopped before it finished',
  DNS_FAILED: 'The server name could not be found',
  SECRET_SHAPE_INVALID: 'The login in the vault has the wrong shape',
  PROVIDER_DISABLED: 'This kind of mailbox is not turned on',
  NO_SAFE_MECHANISM: 'The server offers no safe sign-in method',
  PROTOCOL_ERROR: 'The server answered in a way the platform could not use',
  AUDIT_FAILED: 'The use of the login could not be recorded, so nothing connected',
};

/**
 * Summarises the last cycle in words.
 * @param i The intake.
 * @returns A sentence such as "Finished: 4 listed, 3 stored, 1 refused, 0 skipped"; "No check has run yet" without a cycle; "Running now" while open.
 */
export function describeLastCycle(i: IntakeView): string {
  const c = i.lastCycle;
  if (!c) return 'No check has run yet.';
  if (c.completedAt === null) return 'A check is running now.';
  const result = CYCLE_WORDS[c.resultCode ?? ''] ?? (c.resultCode ? 'Ended with a result this page does not recognise' : 'Finished');
  return `${result}: ${c.listed} listed, ${c.stored} stored, ${c.refused} refused, ${c.skipped} skipped.`;
}

/**
 * The attachments column text of a message.
 * @param m The message row.
 * @returns For example "2 accepted, 1 refused", or "None".
 */
export function describeAttachments(m: IntakeMessageView): string {
  if (m.attachmentsAccepted === 0 && m.attachmentsRefused === 0) return 'None';
  return `${m.attachmentsAccepted} accepted, ${m.attachmentsRefused} refused`;
}

/** Words the codes the intake routes send in a 400, a 403 or a 409 (never a value the user typed). */
const SERVER_CODE_WORDS: Record<string, string> = {
  PROJECT_NOT_LINKED: PROJECT_NOT_LINKED_MESSAGE,
  NAME_INVALID: 'The name is not valid.',
  CONNECTION_REQUIRED: 'Choose the mailbox connection.',
  CONNECTION_INVALID: 'That connection is not a mailbox connection of this tenant.',
  FOLDER_INVALID: 'The folder name is not valid.',
  MOVE_FOLDER_INVALID: 'The move folder is not valid, or it is the same as the watched folder.',
  PROCESSED_ACTION_INVALID: 'The processed action is not valid.',
  POLL_INTERVAL_INVALID: 'The poll interval must be from 60 to 86,400 seconds.',
  MAX_MESSAGES_INVALID: 'Messages per check must be from 1 to 50.',
  FROM_FILTER_INVALID: 'The from filter must be an address or @domain.',
  SUBJECT_FILTER_INVALID: 'The subject text is not valid.',
  ALLOWED_KINDS_INVALID: 'One of the attachment kinds is not known.',
  TARGET_INVALID: 'Choose either a queue or a workflow as the target.',
  TARGET_NOT_IN_PROJECT: 'The queue or workflow is not in this project.',
  TARGET_SHARED_NOT_ALLOWED: 'A shared queue or workflow cannot be a target. Choose one that belongs to this project.',
  STATE_INVALID: 'That state is not valid.',
  INTAKE_RUNNING: 'Stop the intake before changing or deleting it.',
  INTAKE_HAS_MESSAGES: 'This intake has messages, so it cannot be deleted. Stop it instead.',
  CONNECTION_NOT_ACTIVE: 'The mailbox connection has no approved revision yet. A second person must approve it before the intake can start.',
  TARGET_PERMISSION_MISSING: 'You need permission to manage queues (for a queue target) or to start runs (for a workflow target) to do this.',
};

/**
 * Words a failed intake call.
 * @param e Whatever the client rejected with.
 * @param action A short verb phrase such as "start this intake".
 * @returns One sentence per problem (a 400 lists its field codes), or one sentence for anything else.
 */
export function describeIntakeFailure(e: unknown, action: string): string[] {
  if (e instanceof ApiError) {
    if (e.status === 400 && e.errors.length > 0) return [...new Set(e.errors.map((x) => SERVER_CODE_WORDS[x.code] ?? 'A setting was not accepted.'))];
    if ((e.status === 409 || e.status === 403) && e.detail && SERVER_CODE_WORDS[e.detail]) return [SERVER_CODE_WORDS[e.detail]];
    if (e.status === 403) return [`You do not have permission to ${action}.`];
    if (e.status === 404) return ['This intake or project is not available. It may have been deleted, or it is outside what you can access.'];
    if (e.status === 429) return ['Too many requests just now. Wait a minute and try again.'];
    return [e.message || `Could not ${action}.`];
  }
  return [`Could not ${action}.`];
}
