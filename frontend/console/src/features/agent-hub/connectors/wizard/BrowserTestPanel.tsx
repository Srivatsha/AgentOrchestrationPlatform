/**
 * File: BrowserTestPanel.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The Test step of a Browser connection. "Open start page" asks the Runner
 * to open the start page once in a fresh browser, WITHOUT any login (so there is no early submission and nothing is typed anywhere),
 * and shows a plain result: how long it took and the status, or the reason and the fix for each result code. When the browser ended
 * on another site than the start page (`sameOrigin` false) a warning says a login is typed only on the start site. No page text,
 * title or address path is shown: the server stores none.
 */
import type { ConnectionTest } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Button } from '@/shared/ui';
import { FailureAlert } from '../connectorDisplay';
import { useTestJob } from './useTestJob';

/**
 * Words a finished (or expired) browser open test.
 * @param test The test.
 * @returns The tone and the plain sentence: loaded in N ms with the status, or the reason and the fix.
 * @remarks Steps: OK says loaded with the time and status; each failure code has its own sentence with the fix; an expired test says it timed out.
 */
export function describeBrowserTest(test: ConnectionTest): { tone: 'success' | 'warning' | 'error'; text: string } {
  if (test.status === 'Expired') return { tone: 'warning', text: 'The test ran out of time before it finished. Try again.' };
  const status = test.httpStatus !== null && test.httpStatus !== undefined ? ` (status ${test.httpStatus})` : '';
  switch (test.resultCode) {
    case 'OK':
      return { tone: 'success', text: `The start page loaded in ${test.elapsedMs ?? 0} ms${status}.` };
    case 'HTTP_STATUS':
      return { tone: 'error', text: `The start page answered with an error${status}, so it did not load. Check the address, and that the site is up, then try again.` };
    case 'BROWSER_NAVIGATION_FAILED':
      return { tone: 'error', text: 'The browser could not open the start page. Check the address, and that the platform can reach the site, then try again.' };
    case 'BROWSER_BLOCKED':
      return { tone: 'error', text: "The platform does not let a browser open this address. Cloud metadata addresses, link-local addresses and the platform's own servers are always refused, and so is this machine's own address outside Development. Use the public address of the site." };
    case 'BROWSER_BUSY':
      return { tone: 'warning', text: "All of the platform's browsers are busy. Wait a moment and open the start page again." };
    case 'BROWSER_UNAVAILABLE':
      return { tone: 'error', text: 'Browsers are not turned on, or are not installed, where agents run. Ask your platform team to turn them on, then try again.' };
    case 'BROWSER_LOW_MEMORY':
      return { tone: 'warning', text: 'The machine that opens browsers is low on memory right now, so no browser was started. Try again in a few minutes, or ask your platform team to free memory on the Runner.' };
    default:
      return { tone: 'error', text: 'The test did not finish as expected. Try again, or ask your platform team.' };
  }
}

/**
 * Reads the host of the start page for the other-site warning.
 * @param startUrl The start URL.
 * @returns The host (with a port when it has one), or a generic phrase when the address cannot be read.
 */
function startHost(startUrl: string): string {
  try {
    return new URL(startUrl).host;
  } catch {
    return 'you entered';
  }
}

/**
 * The Browser Test panel.
 * @param props The saved connection and revision ids, the start URL (for the warning), the poll interval and the card's one-line description.
 * @returns The explanation, the Open start page button, the progress or result, the other-site warning and any refusal.
 * @remarks Steps: the button posts a `browserOpen` test for the saved Draft (no login, no early submission); the hook polls it; the result is worded by code; sameOrigin false adds the warning.
 */
export function BrowserTestPanel({ connectionId, revisionId, startUrl, pollMs, intro, hideSkipNote }: { connectionId: string; revisionId: string; startUrl: string; pollMs?: number; intro?: string; hideSkipNote?: boolean }) {
  const job = useTestJob(pollMs);
  const done = job.test && (job.test.status === 'Completed' || job.test.status === 'Expired') ? describeBrowserTest(job.test) : null;
  return (
    <div className="flex flex-col gap-3" data-testid="browser-test">
      <p className="text-sm text-ink-soft">{intro ?? 'The platform opens the start page once in a fresh browser, without any login, and tells you whether it loaded.'}</p>
      <p className="text-xs text-ink-muted">{hideSkipNote ? 'No login is used and nothing is typed.' : "No login is used and nothing is typed. You can skip this step and test later from the connection's Test tab."}</p>
      <div>
        <Button variant="primary" disabled={job.running} onClick={() => void job.start(connectionId, { revisionId, kind: 'browserOpen' })}>
          {job.running ? 'Opening...' : 'Open start page'}
        </Button>
      </div>
      {job.failure && <FailureAlert failure={job.failure} />}
      {done && (
        <Alert tone={done.tone === 'error' ? 'danger' : done.tone}>
          <span role="status" data-testid="browser-test-result">{done.text}</span>
        </Alert>
      )}
      {job.test?.status === 'Completed' && job.test.sameOrigin === false && (
        <Alert tone="warning" title="Another site">
          <span data-testid="browser-other-site">{`The start page sent the browser to another site. A login is typed only on the start site ${startHost(startUrl)}.`}</span>
        </Alert>
      )}
    </div>
  );
}
