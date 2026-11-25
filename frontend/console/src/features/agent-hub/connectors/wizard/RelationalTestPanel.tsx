/**
 * File: RelationalTestPanel.tsx
 * Added 2026-11-19 (build-connection-wizard part B). The SQL Server test, shared by the wizard's Test step and the connection's
 * Test tab. The Runner connects once from the execution zone with the vault-held login and reports a stable code, which this
 * panel words in plain language: what happened and what to check. A finished test also lists, in plain words, any extra rights
 * the login has (it should only read). When the platform did not hand the login over  (LOGIN_REFUSED, usually a Draft that is not
 * submitted for approval yet, or a login already approved for a different server) the sentence says so. The rate limit
 * and an already-open job have their own sentences. Nothing the database returned is shown. Revision 2: the refused-login sentence follows the job's host decision (not submitted or bound elsewhere, or approved for this server so the cause is elsewhere).
 */
import { Alert, Button } from '@/shared/ui';
import { FailureAlert, type FrameworkFailure } from '../connectorDisplay';
import { useBeforeRun } from './useBeforeRun';
import { describeRelationalOutcome, describeRelationalProgress, describeRelationalWarnings, isJobOpen } from './relationalMessages';
import { useRelationalJob } from './useRelationalJob';

/**
 * The relational test panel.
 * @param props The connection id, the poll interval (tests shorten it), whether the user may request a test, the sentence about what the test does, and the login's scope name when known (named in a refused-login sentence).
 * @returns The Run test button, the progress words, and the worded result with warnings.
 * @remarks
 * Steps:
 * 0. When the wizard passes `beforeRun`, Run test first records the early submission; a refusal is shown in one line and no test is requested.
 * 1. Run test posts a test job for the connection's Draft (else Active) revision; the hook polls it.
 * 2. While open say what is happening; at the end word the outcome code.
 * 3. List a plain sentence per warning code (the login can write, alter, execute, is sysadmin, or reaches other databases).
 * 4. For LOGIN_REFUSED explain the binding rule: the login goes only to the server of a connection revision a second person approved.
 */
export function RelationalTestPanel({ connectionId, pollMs, canRun = true, intro, scopeName, beforeRun }: { connectionId: string; pollMs?: number; canRun?: boolean; intro?: string; scopeName?: string | null; beforeRun?: () => Promise<FrameworkFailure | null> }) {
  const { job, failure, running, start } = useRelationalJob(pollMs);
  const prep = useBeforeRun(beforeRun);
  const finished = job !== null && !isJobOpen(job);
  const outcome = finished ? describeRelationalOutcome(job, scopeName) : null;
  const warnings = finished && job.outcomeCode === 'OK' ? describeRelationalWarnings(job.warningCodes) : [];
  return (
    <div className="flex flex-col gap-3" data-testid="relational-test">
      {intro && <p className="text-sm text-ink-soft">{intro}</p>}
      {canRun ? (
        <div>
          <Button variant="primary" disabled={running || prep.preparing} onClick={() => void prep.run(() => start(connectionId, 'test'))}>
            {running || prep.preparing ? 'Testing...' : 'Run test'}
          </Button>
        </div>
      ) : (
        <p className="text-xs text-ink-muted">Testing needs permission to manage connectors.</p>
      )}
      {prep.prepFailure && <FailureAlert failure={prep.prepFailure} />}
      {failure && <FailureAlert failure={failure} />}
      {job && isJobOpen(job) && (
        <p role="status" className="text-sm text-ink-soft" data-testid="relational-progress">
          {describeRelationalProgress(job)}
        </p>
      )}
      {outcome && (
        <div data-testid="relational-outcome" data-tone={outcome.tone} data-code={job?.outcomeCode ?? undefined}>
          <Alert tone={outcome.tone === 'success' ? 'success' : outcome.tone === 'expired' ? 'warning' : 'danger'} title={outcome.title}>
            {outcome.message}
          </Alert>
        </div>
      )}
      {warnings.length > 0 && (
        <div data-testid="relational-warnings">
          <Alert tone="warning" title="This login has more rights than it needs">
            <ul className="list-disc pl-5">
              {warnings.map((w) => (
                <li key={w}>{w}</li>
              ))}
            </ul>
          </Alert>
        </div>
      )}
    </div>
  );
}
