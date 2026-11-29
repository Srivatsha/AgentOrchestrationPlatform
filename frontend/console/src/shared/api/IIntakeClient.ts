/**
 * File: IIntakeClient.ts
 * Added 2026-11-20 (build-email-intake). The Console's contract for email intake: a project's intakes (list, create, update,
 * delete, start, stop, recent messages) and a mailbox connection's details and Test or Discover jobs. The shapes mirror the
 * Gateway's camelCase JSON (IntakesController, IntakeService records). Nothing here can hold mail content or a secret: a
 * message row carries a state, a reason CODE, the sender's DOMAIN and counts (never a subject, body, address or file name), a
 * credential is a scope NAME, and mailbox details have no secret member. Every method rejects with an `ApiError`: a 400 lists
 * its field codes in `errors` (path = field, code = stable code), a 409 or 403 carries its code in `detail`.
 */

/** The status of an intake. */
export type IntakeStatus = 'Stopped' | 'Running' | 'Paused';

/** What the Runner does on the mail server after a message is stored. */
export type ProcessedAction = 'Keyword' | 'Move';

/** What an intake creates for each message. */
export type IntakeTargetKind = 'Queue' | 'Workflow';

/** The attachment kinds an intake may allow. */
export type AttachmentKind = 'pdf' | 'png' | 'jpeg' | 'tiff' | 'csv' | 'xlsx';

/** The last cycle of an intake (`IntakeCycleView`). */
export interface IntakeCycle {
  startedAt: string;
  completedAt: string | null;
  /** OK or a stable code, or null while the cycle runs. */
  resultCode: string | null;
  listed: number;
  stored: number;
  refused: number;
  skipped: number;
}

/** One intake as the API returns it (`IntakeView`). */
export interface IntakeView {
  intakeId: string;
  projectId: string;
  name: string;
  connectionId: string;
  status: IntakeStatus;
  /** Why the system paused it (a stable code), or null. */
  pausedReason: string | null;
  folder: string;
  processedAction: ProcessedAction;
  moveFolder: string | null;
  fromFilter: string | null;
  subjectContains: string | null;
  hasAttachment: boolean;
  pollIntervalSeconds: number;
  maxMessagesPerCycle: number;
  allowedKinds: string[];
  targetKind: IntakeTargetKind;
  targetId: string;
  createdAt: string;
  updatedAt: string;
  lastCycle: IntakeCycle | null;
}

/** The body of create and update (`IntakeWriteRequest`). The project comes from the route and the tenant from the token. */
export interface IntakeWriteInput {
  name: string;
  connectionId: string;
  folder: string;
  processedAction: ProcessedAction;
  moveFolder?: string | null;
  /** An address or `@domain`. A convenience, never security (EI-C20). */
  fromFilter?: string | null;
  subjectContains?: string | null;
  hasAttachment?: boolean;
  /** 60 to 86400, default 120. */
  pollIntervalSeconds?: number;
  /** 1 to 50, default 50. */
  maxMessagesPerCycle?: number;
  allowedKinds?: string[];
  targetKind: IntakeTargetKind;
  targetQueueId?: string | null;
  targetWorkflowId?: string | null;
}

/** The state of one intake message row. */
export type IntakeMessageState = 'Claimed' | 'Stored' | 'Delivered' | 'Refused' | 'Skipped' | 'Failed';

/** One recent message (`IntakeMessageView`): states, codes and counts only. */
export interface IntakeMessageView {
  messageId: string;
  state: IntakeMessageState;
  reasonCode: string | null;
  senderDomain: string | null;
  receivedAt: string | null;
  createdAt: string;
  sizeBytes: number;
  attachmentsAccepted: number;
  attachmentsRefused: number;
  queueItemId: string | null;
  runId: string | null;
}

/** The mailbox details of a connection revision (`MailboxDetails`); no secret member exists. */
export interface MailboxDetails {
  protocol: 'imap' | 'graph' | string;
  server: string | null;
  port: number | null;
  security: 'implicitTls' | 'startTls' | string | null;
  /** Microsoft 365 only. */
  mailboxAddress: string | null;
  /** build-send-email-step: the SMTP sending details when "This connection can send email" is on; null or absent when off. IMAP only. */
  send?: MailboxSendDetails | null;
}

/** The sending half of a mailbox connection (`MailboxDetails.send`); no secret member exists, the sign-in comes from each project's link. */
export interface MailboxSendDetails {
  smtpServer: string;
  smtpPort: number;
  /** startTls, implicitTls, or none (port 25, Development only). */
  smtpSecurity: 'startTls' | 'implicitTls' | 'none' | string;
  /** The From address of every message sent through the connection. */
  sendAs: string;
}

/** A mailbox Test or Discover job (`MailboxJobView`). */
export interface MailboxJob {
  jobId: string;
  kind: 'Test' | 'Discover' | string;
  status: 'Pending' | 'Running' | 'Completed' | 'Expired' | string;
  /** OK or a stable code, once finished. */
  resultCode: string | null;
  keywordsSupported: boolean | null;
  moveSupported: boolean | null;
  /** Discover only: folder names (at most 200). */
  folders: string[] | null;
  /** A SendTest job only (build-send-email-step): the plain sentence to show once finished. Never map `resultCode` yourself. */
  message?: string | null;
}

/** The email intake server calls. */
export interface IIntakeClient {
  /** Lists a project's intakes (`workflows.view`). */
  listIntakes(projectId: string): Promise<IntakeView[]>;
  /** Creates an intake, stopped (`intake.manage` plus the target's permission). */
  createIntake(projectId: string, input: IntakeWriteInput): Promise<IntakeView>;
  /** Updates a Stopped or Paused intake (409 `INTAKE_RUNNING` while running). */
  updateIntake(projectId: string, intakeId: string, input: IntakeWriteInput): Promise<IntakeView>;
  /** Deletes a Stopped or Paused intake with no messages (409 `INTAKE_HAS_MESSAGES`). */
  deleteIntake(projectId: string, intakeId: string): Promise<void>;
  /** Starts an intake (409 `CONNECTION_NOT_ACTIVE`, 403 `TARGET_PERMISSION_MISSING`). */
  startIntake(projectId: string, intakeId: string): Promise<IntakeView>;
  /** Stops an intake. */
  stopIntake(projectId: string, intakeId: string): Promise<IntakeView>;
  /** Lists recent messages (`take` 1 to 200, default 50), optionally of one state. */
  listMessages(projectId: string, intakeId: string, options?: { state?: IntakeMessageState; take?: number }): Promise<IntakeMessageView[]>;
  /** Reads a revision's mailbox details. */
  getMailboxDetails(connectionId: string, revisionId: string): Promise<MailboxDetails>;
  /** Saves the Draft revision's mailbox details. */
  putMailboxDetails(connectionId: string, details: MailboxDetails): Promise<MailboxDetails>;
  /** Requests a Test, Discover or sendTest job (202; sendTest mails the signed-in user's own address). 409 while one is open (sendTest: CONNECTION_NOT_APPROVED, SEND_NOT_ENABLED, USER_EMAIL_MISSING with a `message`), 429 `TEST_RATE_LIMITED`. */
  requestMailboxJob(connectionId: string, kind: 'test' | 'discover' | 'sendTest'): Promise<MailboxJob>;
  /** Reads a job. */
  getMailboxJob(connectionId: string, jobId: string): Promise<MailboxJob>;
}
