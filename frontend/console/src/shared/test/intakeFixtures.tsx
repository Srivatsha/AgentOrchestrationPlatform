/**
 * File: intakeFixtures.tsx
 * Added 2026-11-20 (build-email-intake). Test-only fixtures and a fake client for the email intake screens and the mailbox plug-in
 * of the connection wizard: the Mailbox type card as the server returns it, mailbox details, finished Test and Discover jobs, an
 * intake with its last cycle, message rows (states, reason codes and counts only, as the real list sends them) and an email
 * payload. Component tests fake the `IIntakeClient` interface, never the network. No secret appears in any fixture: the login is a
 * scope NAME, and there is no message text or address in a message row.
 */
import { vi, type Mock } from 'vitest';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import type { IIntakeClient, IntakeMessageView, IntakeView, MailboxDetails, MailboxJob } from '@/shared/api/IIntakeClient';

export const PROJECT_ID = '11111111-0000-0000-0000-0000000000a1';
export const INTAKE_ID = '22222222-0000-0000-0000-0000000000b1';
export const QUEUE_ID = '33333333-0000-0000-0000-0000000000c1';
export const WORKFLOW_ID = '44444444-0000-0000-0000-0000000000d1';
export const ARTIFACT_GUID = '55555555-0000-0000-0000-0000000000e1';

/** The Mailbox card, as the server returns it once a Runner reported the Mailbox engine with imap. */
export const MAILBOX_CARD: ConnectionTypeCard = {
  typeKey: 'mailbox',
  displayName: 'Mailbox (email)',
  group: 'Services',
  iconKey: 'mailbox',
  status: 'available',
  engine: 'Mailbox',
  provider: 'imap',
  formSchema: {
    fields: [
      { name: 'name', label: 'Name', type: 'text', required: true, defaultValue: null, options: null, helpText: 'A short name for this mailbox, unique in your tenant.' },
      { name: 'description', label: 'Description', type: 'text', required: false, defaultValue: null, options: null, helpText: 'What this mailbox receives.' },
      { name: 'protocol', label: 'Protocol', type: 'select', required: true, defaultValue: 'imap', options: ['imap', 'graph'], helpText: 'IMAP over TLS, or Microsoft 365.' },
      { name: 'server', label: 'IMAP server', type: 'text', required: false, defaultValue: null, options: null, helpText: 'The IMAP server name.' },
      { name: 'port', label: 'Port', type: 'integer', required: false, defaultValue: '993', options: null, helpText: '993 for TLS from the first byte.' },
      { name: 'security', label: 'Security', type: 'select', required: false, defaultValue: 'implicitTls', options: ['implicitTls', 'startTls'], helpText: 'TLS is always required.' },
      { name: 'mailboxAddress', label: 'Mailbox address', type: 'text', required: false, defaultValue: null, options: null, helpText: 'Microsoft 365 only.' },
      { name: 'scope', label: 'Mailbox login', type: 'credential-scope', required: true, defaultValue: null, options: null, helpText: 'Pick a login by name.' },
    ],
    jsonSchema: '{}',
  },
  test: { kind: 'mailboxTest', description: 'The Runner connects over TLS with the vault-held login and opens INBOX.' },
  discover: [{ key: 'folders', label: 'Folders', description: 'The Runner lists the mailbox folders.' }],
};

/** Mailbox details of a revision. */
export const MAILBOX_DETAILS: MailboxDetails = { protocol: 'imap', server: 'imap.example.com', port: 993, security: 'implicitTls', mailboxAddress: null };

/** A finished mailbox Test job (OK, both capabilities) unless overridden. */
export function mailboxJob(over: Partial<MailboxJob> = {}): MailboxJob {
  return { jobId: 'mj-1', kind: 'Test', status: 'Completed', resultCode: 'OK', keywordsSupported: true, moveSupported: true, folders: null, ...over };
}

/** A finished Discover job with three folders, one with markup in its name. */
export function folderJob(over: Partial<MailboxJob> = {}): MailboxJob {
  return mailboxJob({ jobId: 'mj-2', kind: 'Discover', keywordsSupported: null, moveSupported: null, folders: ['INBOX', 'Invoices/2026', '<b>Archive</b>'], ...over });
}

/** An intake with a finished last cycle. */
export function intake(over: Partial<IntakeView> = {}): IntakeView {
  return {
    intakeId: INTAKE_ID,
    projectId: PROJECT_ID,
    name: 'Supplier invoices',
    connectionId: '99999999-0000-0000-0000-0000000000f1',
    status: 'Stopped',
    pausedReason: null,
    folder: 'INBOX',
    processedAction: 'Keyword',
    moveFolder: null,
    fromFilter: '@supplier.example',
    subjectContains: null,
    hasAttachment: true,
    pollIntervalSeconds: 120,
    maxMessagesPerCycle: 50,
    allowedKinds: ['pdf', 'png'],
    targetKind: 'Queue',
    targetId: QUEUE_ID,
    createdAt: '2026-11-20T08:00:00Z',
    updatedAt: '2026-11-20T08:00:00Z',
    lastCycle: { startedAt: '2026-11-20T09:00:00Z', completedAt: '2026-11-20T09:00:04Z', resultCode: 'OK', listed: 4, stored: 3, refused: 1, skipped: 0 },
    ...over,
  };
}

/** Message rows: delivered to a queue item, refused (too large), skipped (filtered). */
export const MESSAGES: IntakeMessageView[] = [
  { messageId: 'm1', state: 'Delivered', reasonCode: null, senderDomain: 'supplier.example', receivedAt: '2026-11-20T08:55:00Z', createdAt: '2026-11-20T09:00:01Z', sizeBytes: 12000, attachmentsAccepted: 2, attachmentsRefused: 1, queueItemId: 'qi-1', runId: null },
  { messageId: 'm2', state: 'Refused', reasonCode: 'MESSAGE_TOO_LARGE', senderDomain: 'big.example', receivedAt: '2026-11-20T08:56:00Z', createdAt: '2026-11-20T09:00:02Z', sizeBytes: 30000000, attachmentsAccepted: 0, attachmentsRefused: 0, queueItemId: null, runId: null },
  { messageId: 'm3', state: 'Skipped', reasonCode: 'FILTERED', senderDomain: 'other.example', receivedAt: null, createdAt: '2026-11-20T09:00:03Z', sizeBytes: 900, attachmentsAccepted: 0, attachmentsRefused: 0, queueItemId: null, runId: 'run-9' },
];

/** A fake intake client: every method a `vi.fn` with a sensible default answer. */
export function fakeIntakeClient(over: Partial<IIntakeClient> = {}): IIntakeClient & { [K in keyof IIntakeClient]: Mock } {
  return {
    listIntakes: vi.fn().mockResolvedValue([intake()]),
    createIntake: vi.fn().mockResolvedValue(intake()),
    updateIntake: vi.fn().mockResolvedValue(intake()),
    deleteIntake: vi.fn().mockResolvedValue(undefined),
    startIntake: vi.fn().mockResolvedValue(intake({ status: 'Running' })),
    stopIntake: vi.fn().mockResolvedValue(intake({ status: 'Stopped' })),
    listMessages: vi.fn().mockResolvedValue(MESSAGES),
    getMailboxDetails: vi.fn().mockResolvedValue(MAILBOX_DETAILS),
    putMailboxDetails: vi.fn().mockImplementation((_id: string, d: MailboxDetails) => Promise.resolve(d)),
    requestMailboxJob: vi.fn().mockResolvedValue(mailboxJob({ status: 'Pending', resultCode: null, keywordsSupported: null, moveSupported: null })),
    getMailboxJob: vi.fn().mockResolvedValue(mailboxJob()),
    ...over,
  } as IIntakeClient & { [K in keyof IIntakeClient]: Mock };
}

/** An email payload as the intake stores it (schemaVersion 1), with hostile text in every member. */
export function emailPayload(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    source: 'email',
    untrusted: true,
    schemaVersion: 1,
    intakeId: INTAKE_ID,
    messageId: 'm1',
    from: { address: 'ap@supplier.example', domain: 'supplier.example' },
    subject: 'Invoice <script>alert(1)</script> https://evil.example/pay',
    receivedAt: '2026-11-20T08:55:00Z',
    messageIdHeaderSha256: 'a'.repeat(64),
    possibleDuplicate: true,
    senderAuthentication: { status: 'trusted', dmarc: 'pass', spf: 'pass', dkim: 'fail' },
    bodyText: 'Please pay <a href="https://evil.example">now</a>\n<img src=x onerror=alert(1)> mailto:boss@evil.example',
    bodyTruncated: true,
    bodyFromHtml: true,
    attachments: [{ artifactId: ARTIFACT_GUID, fileName: '<b>invoice.pdf</b>', contentType: 'application/pdf', sizeBytes: 2048, sha256: 'b'.repeat(64) }],
    refusedAttachments: [{ fileName: 'macros.xlsx', reason: 'MACRO_WORKBOOK', sizeBytes: 5000 }],
    ...over,
  };
}
