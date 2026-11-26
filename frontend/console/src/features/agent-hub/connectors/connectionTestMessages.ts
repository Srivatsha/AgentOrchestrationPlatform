/**
 * File: connectionTestMessages.ts
 * Added 2026-11-18 (build-connector-framework). Plain-language wording of a connection test: one sentence per result
 * code and one per non-final status. The server reports only a generic code (nothing the probe saw is stored), so the
 * words here say what the code means and what to check next, never more. No server text is shown.
 */
import type { ConnectionTest, ConnectionTestResultCode } from '@/shared/api/IConnectorFrameworkClient';

/** Whether a test is finished: Completed or Expired. */
export function isTerminal(t: ConnectionTest): boolean {
  return t.status === 'Completed' || t.status === 'Expired';
}

/** The outcome to show for a finished test. */
export interface TestOutcome {
  /** `success` for OK, `failure` for any other code, `expired` when the runner never picked it up. */
  readonly tone: 'success' | 'failure' | 'expired';
  readonly title: string;
  readonly message: string;
}

/**
 * Words a finished test.
 * @param t A Completed or Expired test.
 * @param revisionStatus The tested revision's status when the caller knows it. A Draft is tested without the credential, so a 401 or 403 is expected there. "NotSent" means the Runner reported that it did not send the credential (the destination is not an approved connection's, or the Draft is not submitted), whatever the revision's status: an Active revision's test reports it too.
 * @returns The title and sentence.
 * @remarks Steps: Expired means no runner finished it in time; a Completed test is worded by its result code, with the HTTP status and elapsed time added where the server sent them; an unknown code gets a neutral sentence.
 */
export function describeTestOutcome(t: ConnectionTest, revisionStatus?: string): TestOutcome {
  if (t.status === 'Expired') {
    return { tone: 'expired', title: 'The test expired', message: 'No test runner finished this test in time, so there is no result. Try again in a moment.' };
  }
  const took = t.elapsedMs !== null ? ` in ${t.elapsedMs} ms` : '';
  const status = t.httpStatus !== null ? ` (HTTP ${t.httpStatus})` : '';
  const messages: Record<ConnectionTestResultCode, string> = {
    OK: `The connection worked: the server answered${status}${took}.`,
    HOST_NOT_ALLOWED: "This address isn't allowed: cloud metadata, link-local, the platform's own servers, and loopback outside Development are always refused. Check the base URL.",
    PRIVATE_ADDRESS: 'This address points to a private or internal network address, which connections cannot use. Use the public address of the service.',
    DNS_FAILED: 'The host name could not be found. Check the spelling of the base URL.',
    CONNECT_FAILED: 'Could not connect to the server. It may be down, or the port may be wrong or blocked. It can also be a credential problem on the test runner; an Admin can see the reason in the audit.',
    TLS_FAILED: 'The secure connection failed. The server certificate may be invalid, expired or not trusted.',
    TIMEOUT: `The server did not answer in time${took}. It may be slow or unreachable.`,
    HTTP_STATUS: `The server is reachable but answered with an error status${status}. Check the base URL path, the parameters and the credential scope.`,
    REDIRECT_NOT_FOLLOWED: 'The server redirected the request. Redirects are not followed: use the final address as the base URL.',
    BROWSER_NAVIGATION_FAILED: 'The browser could not open the start page. Check the address, and that the platform can reach the site.',
    BROWSER_BLOCKED: 'The platform does not let a browser open this address. Use the public address of the site.',
    BROWSER_BUSY: "All of the platform's browsers are busy. Wait a moment and try again.",
    BROWSER_UNAVAILABLE: 'Browsers are not turned on, or are not installed, where agents run. Ask your platform team.',
    BROWSER_LOW_MEMORY: 'The machine that opens browsers is low on memory right now. Try again in a few minutes, or ask your platform team to free memory on the Runner.',
  };
  if (t.resultCode === 'HTTP_STATUS' && (t.httpStatus === 401 || t.httpStatus === 403)) {
    const message =
      revisionStatus === 'NotSent'
        ? `The server rejected the request${status}. The credential was not sent with this call (see below), so a 401 or 403 is expected until this revision is submitted for approval (Run test does this for you), or if the credential is approved for a different server, until this revision is approved.`
        : revisionStatus === 'Draft'
        ? `The server rejected the request${status}. A Draft revision is tested without the credential, so a 401 or 403 is expected until it is submitted for approval (Run test does this for you) or the connection is published.`
        : revisionStatus === 'Active'
          ? `The server rejected the credential${status}. Check the credential scope and that the secret in the vault is current.`
          : `The server rejected the credential${status}. Check the credential scope and that the secret in the vault is current. A Draft revision is tested without the credential, so a 401 or 403 is expected there until the connection is published.`;
    return { tone: 'failure', title: 'Connection test failed', message };
  }
  const code = t.resultCode;
  if (code === 'OK') return { tone: 'success', title: 'Connection OK', message: messages.OK };
  if (code && code in messages) return { tone: 'failure', title: 'Connection test failed', message: messages[code] };
  return { tone: 'failure', title: 'Connection test failed', message: 'The test finished with a result this page does not recognise. Try again, and check the base URL.' };
}

/**
 * Words a test that is still going.
 * @param t A Pending or Running test.
 * @returns A short status sentence.
 */
export function describeTestProgress(t: ConnectionTest): string {
  return t.status === 'Running' ? 'Testing the connection…' : 'Waiting for a test runner to pick this up…';
}
