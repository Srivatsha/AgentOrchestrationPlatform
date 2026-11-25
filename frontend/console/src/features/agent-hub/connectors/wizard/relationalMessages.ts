/**
 * File: relationalMessages.ts
 * Added 2026-11-19 (build-connection-wizard part B). Plain-language wording for the SQL Server (relational) Test and Discover
 * jobs: one sentence per outcome code, one per write-right warning code, and the sentences for a refused request (an open job,
 * the rate limit). The server sends only stable codes and fixed text; these words say what a code means and what to do next.
 * Nothing the database returned is shown: items carry names and counts only, and no server, login or SQL text appears here.
 * Revision 2: LOGIN_REFUSED is worded per the job's `hostDecision` (NotListed, Listed, Unknown) and names the login
 * (a scope NAME, never a secret) when the caller knows it. Updated 2026-11-25 (build-destination-simplification): there is no allowed-hosts list;
 * a login goes only to the destination of the connection revision a second person approved, so the words explain that rule (NoAllowedHosts is retired).
 */
import type { RelationalJob } from '@/shared/api/IConnectionWizardClient';

/** Whether a job is still open (waiting for a Runner or running). */
export function isJobOpen(job: RelationalJob): boolean {
  return job.status === 'Pending' || job.status === 'Running';
}

/** The sentence for a request refused with 429 TEST_RATE_LIMITED. */
export const RELATIONAL_RATE_LIMIT_MESSAGE = 'Too many tests or discoveries just now for you or for this connection. Wait a while and try again.';

/** The sentence for a request refused with 409 because a job is already open. */
export const RELATIONAL_JOB_OPEN_MESSAGE = 'A test or discovery for this connection is already running. Wait for it to finish.';

/** The outcome to show for a finished job. */
export interface RelationalOutcome {
  /** success for OK, failure for any other code, expired when no Runner picked it up. */
  tone: 'success' | 'failure' | 'expired';
  title: string;
  message: string;
}

/**
 * Words a refused login precisely.
 * @param decision The job's `hostDecision` (null or missing when the server did not send one).
 * @param scope The login's scope NAME when known, else empty.
 * @returns The sentence.
 * @remarks Steps: NotListed says the login was not sent because the revision was not submitted for approval yet, or the login is already approved for a different server; Listed says the login is bound to this server so the cause is elsewhere; Unknown and no value give the generic binding sentence.
 */
export function describeLoginRefused(decision: string | null | undefined, scope?: string | null): { message: string } {
  const login = scope && scope.trim() !== '' ? `login ${scope.trim()}` : 'the login you picked';
  switch (decision) {
    case 'NotListed':
      return { message: `The platform did not send ${login} to this server. Either this revision is not submitted for approval yet (use "Submit for approval to test with the login"), or this login is already approved for a different server; get this revision approved first or test without the login.` };
    case 'Listed':
      return { message: `${login} is approved for this server, so the refusal has another cause: most likely no SQL login is stored for it. Store it in the vault (in Development, run dev-services-up, which loads scripts/.logs/dev-logins.json). An Admin can see the reason in the audit.` };
    default:
      return { message: `The platform did not hand the database login to the Runner for this Draft. A login goes only to the server of a connection a second person approved: submit this revision for approval to test with the login. An Admin can see the reason in the audit.` };
  }
}

/**
 * Words the progress of an open job.
 * @param job An open job.
 * @returns A sentence for Pending or Running.
 */
export function describeRelationalProgress(job: RelationalJob): string {
  const what = job.kind === 'Test' ? 'the test' : 'the discovery';
  return job.status === 'Pending' ? `Waiting for a Runner to pick up ${what}...` : `The Runner is working on ${what} from the execution zone...`;
}

/**
 * Words a finished job.
 * @param job A job that is not Pending or Running.
 * @param scope The login's scope NAME when the caller knows it (used to word LOGIN_REFUSED).
 * @returns The tone, title and sentence.
 * @remarks Steps: Expired means no Runner finished it; OK is success (with the time for a test, the counts for a discovery); every other code has its own sentence saying what to check; an unknown code gets a neutral sentence.
 */
export function describeRelationalOutcome(job: RelationalJob, scope?: string | null): RelationalOutcome {
  const isTest = job.kind === 'Test';
  if (job.status === 'Expired') {
    return { tone: 'expired', title: isTest ? 'The test expired' : 'The discovery expired', message: 'No Runner finished this in time, so there is no result. Try again in a moment.' };
  }
  const code = job.outcomeCode ?? '';
  if (code === 'OK') {
    return isTest
      ? { tone: 'success', title: 'Connection OK', message: `The Runner signed in with the vault login and reached the database${job.elapsedMs !== null ? ` in ${job.elapsedMs} ms` : ''}.` }
      : { tone: 'success', title: 'Tables and views found', message: `The Runner found ${job.objectCount ?? 0} table${job.objectCount === 1 ? '' : 's'} and views with ${job.columnCount ?? 0} columns that this login can read.` };
  }
  const failed = isTest ? 'Connection test failed' : 'Discovery failed';
  const messages: Record<string, string> = {
    SERVER_NOT_ALLOWED: "This server isn't allowed: cloud metadata, link-local, the platform's own servers, and loopback outside Development are always refused.",
    ADDRESS_NOT_ALLOWED: 'This server resolves to an address the platform may not connect to (for example a private or internal address). Use the address of the database server itself.',
    TLS_NOT_ALLOWED: 'This encryption setting is not allowed here. Use Mandatory or Strict encryption.',
    DNS_FAILED: 'The server name could not be found. Check the spelling of the server.',
    DB_UNREACHABLE: 'Could not connect to the server. It may be down, or the port may be wrong or blocked.',
    DB_TLS_FAILED: 'The secure connection failed. The server certificate may be invalid, expired or not trusted. For a Development server with a self-signed certificate, tick "Trust the server certificate (Development only)" on the connection.',
    DB_LOGIN_FAILED: 'The server refused the login: the user name or password stored for this credential is wrong, or the login may not open this database. Update the login in the vault (in Development, edit scripts/.logs/dev-logins.json and re-run dev-services-up).',
    DB_TIMEOUT: 'The server did not answer in time. It may be slow or unreachable.',
    DATABASE_MISMATCH: 'The connection reached a server, but the database name does not match what was entered. Check the database name.',
    LOGIN_SOURCE_UNAVAILABLE: "The Credential Broker could not supply the database login: it is not reachable, or it rejected the Runner's key. In Development, restart dev-services-up so the Broker and the Runner use the same key pair. An Admin can see the reason in the audit.",
    ENGINE_NOT_AVAILABLE: 'No Runner currently offers the SQL Server engine, so this cannot run. Ask the platform team.',
    CONNECTION_NOT_FOUND: 'This connection or its revision could not be found. Reload the page.',
  };
  if (code === 'LOGIN_REFUSED') {
    const refused = describeLoginRefused(job.hostDecision, scope);
    return { tone: 'failure', title: failed, message: refused.message };
  }
  return { tone: 'failure', title: failed, message: messages[code] ?? 'It finished with a result this page does not recognise. Try again, and check the details.' };
}

/** The plain sentence for each write-right warning of a finished Test. */
const WARNING_TEXT: Record<string, string> = {
  LOGIN_CAN_WRITE: 'This login can write data. Use a read-only login.',
  LOGIN_CAN_ALTER: 'This login can change the structure of the database. Use a read-only login.',
  LOGIN_CAN_EXECUTE: 'This login can run stored procedures, which may change data. Use a read-only login.',
  LOGIN_IS_SYSADMIN: 'This login is a server administrator (sysadmin). Use a login that can only read.',
  LOGIN_CAN_REACH_OTHER_DATABASES: 'This login can reach other databases on the server. Limit it to this database.',
};

/**
 * Words the warning codes of a Test.
 * @param codes The job's warning codes.
 * @returns One sentence per code (an unknown code gets a neutral sentence), in the server's order.
 */
export function describeRelationalWarnings(codes: readonly string[]): string[] {
  return codes.map((c) => WARNING_TEXT[c] ?? 'This login has more rights than a read-only connection needs. Use a read-only login.');
}
