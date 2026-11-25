/**
 * File: ConnectionTestPanel.tsx
 * Added 2026-11-18 (build-connector-framework). The "Test connection" control of one connection. A test is a short job in
 * the execution zone, not a call from this page, so the button posts a request (202) and the panel then polls the
 * test until it is Completed or Expired, saying in words what is happening (waiting for a runner, testing) and, at the
 * end, what the generic result code means and what to check. Requesting while a test is open (409) or too often (429)
 * has its own sentence. Polling stops on a terminal state and when the panel unmounts. Needs `connectors.manage`.
 */
import { useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionRevisionRecord, ConnectionTest } from '@/shared/api/IConnectorFrameworkClient';
import { Button } from '@/shared/ui';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';
import { isTerminal } from './connectionTestMessages';
import { DraftTestResult } from './wizard/DraftTestResult';
import { useConnectorAccess } from './useConnectorAccess';

/**
 * The test panel.
 * @param props The connection, its revisions (the Active one, else the Draft, is tested by default) and the poll interval in milliseconds (tests shorten it).
 * @returns A revision choice, the Test connection button and the live result.
 * @remarks
 * Steps:
 * 1. Test connection posts a request for the chosen revision; a failure is worded (409 open test, 429 rate limit) and nothing starts.
 * 2. After a 202, poll `getTest` every `pollMs` until the status is Completed or Expired; a failed poll is shown and polling stops.
 * 3. Show progress words while Pending or Running, then the outcome: success, a plain explanation of the failure code, or expired.
 */
export function ConnectionTestPanel({ connectionId, revisions, pollMs = 1500, beforeRun }: { connectionId: string; revisions: readonly ConnectionRevisionRecord[]; pollMs?: number; beforeRun?: () => Promise<FrameworkFailure | null> }) {
  const { connectionsClient, connectionWizardClient } = useClients();
  const access = useConnectorAccess();
  const testable = revisions.filter((r) => r.status === 'Active' || r.status === 'Draft');
  const preferred = testable.find((r) => r.status === 'Active') ?? testable[0];
  const [revisionId, setRevisionId] = useState(preferred?.revisionId ?? '');
  const [path, setPath] = useState('');
  const [test, setTest] = useState<ConnectionTest | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [starting, setStarting] = useState(false);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  // Poll while the test is open.
  const openTestId = test && !isTerminal(test) ? test.testId : null;
  useEffect(() => {
    if (!openTestId) return undefined;
    const handle = window.setTimeout(() => {
      connectionsClient
        .getTest(connectionId, openTestId)
        .then((t) => {
          if (alive.current) setTest(t);
        })
        .catch((e: unknown) => {
          if (alive.current) {
            setFailure(describeFrameworkFailure(e, 'read the test result'));
            setTest(null);
          }
        });
    }, pollMs);
    return () => window.clearTimeout(handle);
  }, [openTestId, test, connectionId, connectionsClient, pollMs]);

  /** Requests a test of the chosen revision. */
  async function start() {
    setFailure(null);
    setTest(null);
    setStarting(true);
    try {
      // Updated 2026-11-25 (build-setup-getting-started): a Draft with a login is submitted first (same submit route as the header button).
      if (beforeRun && testable.find((r) => r.revisionId === revisionId)?.status === 'Draft') {
        const refused = await beforeRun();
        if (refused) {
          if (alive.current) setFailure(refused);
          return;
        }
      }
      const requested =
        path.trim() === ''
          ? await connectionsClient.requestTest(connectionId, revisionId || undefined)
          : await connectionWizardClient.requestTest(connectionId, { revisionId: revisionId || undefined, kind: 'testRequest', method: 'GET', path: path.trim() });
      if (alive.current) setTest(requested);
    } catch (e) {
      if (alive.current) setFailure(describeFrameworkFailure(e, 'request a test'));
    } finally {
      if (alive.current) setStarting(false);
    }
  }

  const testedRevision = test ? revisions.find((r) => r.revisionId === test.revisionId) : undefined;

  return (
    <section aria-label="Test connection" className="flex flex-col gap-3">
      <h3 className="font-display text-lg font-semibold text-ink">Test connection</h3>
      {testable.length === 0 ? (
        <p className="text-sm text-ink-soft">There is no Active or Draft revision to test.</p>
      ) : (
        <div className="flex flex-wrap items-end gap-3">
          <div>
            <label className="field-label" htmlFor="test-revision">
              Revision to test
            </label>
            <select id="test-revision" className="field-input" value={revisionId} onChange={(e) => setRevisionId(e.target.value)}>
              {testable.map((r) => (
                <option key={r.revisionId} value={r.revisionId}>{`Revision ${r.revisionNumber} (${r.status})`}</option>
              ))}
            </select>
          </div>
          {access.canManage && (
            <div>
              <label className="field-label" htmlFor="test-path">
                Test request path (optional)
              </label>
              <input id="test-path" className="field-input" value={path} placeholder="/health" onChange={(e) => setPath(e.target.value)} />
            </div>
          )}
          {access.canManage && (
            <Button variant="primary" disabled={starting || (test !== null && !isTerminal(test))} onClick={() => void start()}>
              Test connection
            </Button>
          )}
        </div>
      )}
      {!access.canManage && <p className="text-xs text-ink-muted">Testing needs permission to manage connectors.</p>}
      <p className="text-xs text-ink-muted">The test only checks that the server is reachable from the platform, or sends one read-only GET to the path above. It runs as a short job and does not change anything. A credential is sent only to a host on its scope's allowed list.</p>
      {failure && <FailureAlert failure={failure} />}
      <DraftTestResult test={test} scope={testedRevision?.credentialScopeName} revisionStatus={testedRevision?.status} />
    </section>
  );
}
