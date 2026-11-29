/**
 * File: mailboxMessages.ts
 * Added 2026-11-20 (build-email-intake). Plain-language wording for the mailbox Test and Discover jobs: one sentence per result
 * code, the sentences for a refused request (an open job, the rate limit), and the words for what a Test found out about the
 * server (custom keywords, MOVE). The server sends only stable codes; these words say what a code means and what to do next.
 * Nothing the mail server returned is shown except folder NAMES (rendered as text by the caller): no message, address or
 * server banner appears here.
 */
import type { MailboxJob } from '@/shared/api/IIntakeClient';

/** Whether a job is still open (waiting for a Runner or running). */
export function isMailboxJobOpen(job: MailboxJob): boolean {
  return job.status === 'Pending' || job.status === 'Running';
}

/** The sentence for a send-test request refused with 429 TEST_RATE_LIMITED when the server sent none (the server's own `message` is preferred). */
export const SEND_TEST_RATE_LIMIT_MESSAGE = 'A test email is already being sent. Wait for it to finish.';

/** The sentence for a request refused with 429 TEST_RATE_LIMITED. */
export const MAILBOX_RATE_LIMIT_MESSAGE = 'Too many tests or folder lists just now for you or for this connection. Wait a while and try again.';

/** The sentence for a request refused with 409 because a job is already open. */
export const MAILBOX_JOB_OPEN_MESSAGE = 'A test or folder list for this connection is already running. Wait for it to finish.';

/** The outcome to show for a finished job. */
export interface MailboxOutcome {
  /** success for OK, failure for any other code, expired when no Runner picked it up. */
  tone: 'success' | 'failure' | 'expired';
  title: string;
  message: string;
}

/** One plain sentence per result code of a failed job. */
const FAILURE_TEXT: Record<string, string> = {
  SERVER_NOT_ALLOWED: "This server isn't allowed: cloud metadata, link-local, the platform's own servers, and loopback outside Development are always refused.",
  ADDRESS_NOT_ALLOWED: 'This server resolves to an address the platform may not connect to (for example a private or internal address). Use the address of the mail server itself.',
  DNS_FAILED: 'The server name could not be found. Check the spelling of the server.',
  CONNECT_FAILED: 'Could not connect to the server. It may be down, or the port may be wrong or blocked.',
  TLS_FAILED: 'The secure connection failed. The server certificate may be invalid, expired or not trusted, or the port and security setting do not match.',
  AUTH_FAILED: 'The server refused the login. Check that the login in the vault is current and may open this mailbox.',
  NO_SAFE_MECHANISM: 'The server only offers sign-in methods the platform does not use over a secure connection. Ask the mail administrator to enable a standard method.',
  FOLDER_NOT_FOUND: 'The folder was not found on the server.',
  KEYWORDS_NOT_SUPPORTED: 'This server does not accept custom keywords, so messages cannot be marked as handled this way. Choose "move to a folder" in the intake, or use another server.',
  PROTOCOL_ERROR: 'The server answered in a way the platform could not use. Try again; if it keeps happening, ask the mail administrator.',
  TIMEOUT: 'The server did not answer in time. It may be slow or unreachable.',
  SECRET_SHAPE_INVALID: 'The login in the vault is not in the shape a mailbox needs (a user name and a password). Ask an Admin to store it again.',
  PROVIDER_DISABLED: 'Reading this kind of mailbox is not turned on for this platform. Microsoft 365 is not available yet.',
  THROTTLED: 'The mail server asked the platform to slow down. Wait a while and try again.',
  DETAILS_MISSING: 'This connection has no mailbox details yet. Go back to Details and save them.',
  LEASE_UNAVAILABLE: 'The platform could not get the mailbox login from the vault just now. Try again; if it keeps happening, an Admin can see the reason in the audit.',
  HOST_MISMATCH: 'The server about to be contacted was not the one the login was approved for, so nothing was sent and nothing connected. This can happen when the mailbox details changed in between. Run the test again, or check the connection\'s details.',
  AUDIT_FAILED: 'The platform could not record the use of the login, so it did not connect. Try again; an Admin can check the audit.',
};

/**
 * Words the progress of an open job.
 * @param job An open job.
 * @returns A sentence for Pending or Running.
 */
export function describeMailboxProgress(job: MailboxJob): string {
  const what = job.kind === 'Test' ? 'the test' : 'the folder list';
  return job.status === 'Pending' ? `Waiting for a Runner to pick up ${what}...` : `The Runner is working on ${what} from the execution zone...`;
}

/**
 * Words a finished job.
 * @param job A job that is not Pending or Running.
 * @param scope The login's scope NAME when the caller knows it (used to word a host that is not allowed).
 * @returns The tone, title and sentence.
 * @remarks Steps: Expired means no Runner finished it; OK is success (a Test says what the server supports, Discover says how many folders); HOST_NOT_LISTED says the login goes only to the server of an approved connection revision; every other code has its own sentence; an unknown code gets a neutral one.
 */
export function describeMailboxOutcome(job: MailboxJob, scope?: string | null): MailboxOutcome {
  const isTest = job.kind === 'Test';
  if (job.status === 'Expired') {
    return { tone: 'expired', title: isTest ? 'The test expired' : 'The folder list expired', message: 'No Runner finished this in time, so there is no result. Try again in a moment.' };
  }
  const code = job.resultCode ?? '';
  if (code === 'OK') {
    return isTest
      ? { tone: 'success', title: 'Connection OK', message: 'The Runner signed in with the vault login and opened the inbox. No message was read.' }
      : { tone: 'success', title: 'Folders found', message: `The Runner found ${job.folders?.length ?? 0} folder${job.folders?.length === 1 ? '' : 's'}. Only the names are shown.` };
  }
  const failed = isTest ? 'Connection test failed' : 'Folder list failed';
  if (code === 'HOST_NOT_LISTED') {
    const login = scope && scope.trim() !== '' ? `login ${scope.trim()}` : 'the login you picked';
    return { tone: 'failure', title: failed, message: `The platform did not send ${login} to this server. A login goes only to the server of a connection a second person approved: submit this revision for approval to test with the login, or, if the login is already approved for a different server, get this revision approved first or test without the login.` };
  }
  return { tone: 'failure', title: failed, message: FAILURE_TEXT[code] ?? 'It finished with a result this page does not recognise. Try again, and check the details.' };
}

/**
 * Words what a finished Test found out about the server.
 * @param job A finished Test job with result OK.
 * @returns One sentence about custom keywords and one about MOVE (empty when the job did not report them).
 */
export function describeMailboxCapabilities(job: MailboxJob): string[] {
  const lines: string[] = [];
  if (job.keywordsSupported !== null) {
    lines.push(job.keywordsSupported ? 'The server accepts custom keywords, so an intake can mark handled messages with a keyword.' : 'The server does not accept custom keywords. An intake cannot mark messages this way on this server.');
  }
  if (job.moveSupported !== null) {
    lines.push(job.moveSupported ? 'The server can move messages, so an intake can also move handled messages to a folder.' : 'The server cannot move messages, so an intake can only mark them with a keyword.');
  }
  return lines;
}
