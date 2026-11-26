/**
 * File: TestStep.tsx
 * Added 2026-11-19 (build-connection-wizard). Step 3 of the wizard: ask the Runner to test the saved Draft with a
 * plain-language result. The test is one read-only request (or a reachability check) sent from the execution zone, never
 * from this page. The result says what happened in words, says exactly when the credential was NOT sent because the
 * revision is not submitted for approval or the credential is approved for a different server, shows a short redacted preview, and has its own sentence for the rate
 * limit. Testing is optional: the user can go on without it. A SQL Server type (test kind `relationalTest`) shows the relational
 * test panel instead: a Runner job with the vault login, worded per outcome code with the login's warnings (part B).
 * Updated 2026-11-26 (build-browser-connection-wizard): a Browser type (test kind `browserOpen`) shows the Browser panel: "Open start page", with no login and no early submission.
 * Updated 2026-11-25 (build-setup-getting-started): `beforeRun` (the wizard's early submit) runs before the test in the same click.
 */
import { Button } from '@/shared/ui';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { FailureAlert, type FrameworkFailure } from '../connectorDisplay';
import { BrowserTestPanel } from './BrowserTestPanel';
import { useBeforeRun } from './useBeforeRun';
import { DraftTestResult } from './DraftTestResult';
import { MailboxTestPanel } from './MailboxPanels';
import { RelationalTestPanel } from './RelationalTestPanel';
import { testRequestFor, type DetailsValues } from './wizardModel';
import { useTestJob } from './useTestJob';

/**
 * The Test step.
 * @param props The type card, the Details values, the saved connection and revision ids, the poll interval (tests shorten it), and the optional early-submit call that runs before the test.
 * @returns The explanation, the Run test button, the progress or result and any refusal.
 * @remarks Steps: Run test posts a reachability or test-request job for the saved Draft; the hook polls it; the result component words the outcome, the credential sentence and the preview.
 */
export function TestStep({ card, values, connectionId, revisionId, pollMs, beforeRun }: { card: ConnectionTypeCard; values: DetailsValues; connectionId: string; revisionId: string; pollMs?: number; beforeRun?: () => Promise<FrameworkFailure | null> }) {
  const job = useTestJob(pollMs);
  const prep = useBeforeRun(beforeRun);
  if (card.test?.kind === 'browserOpen') {
    return <BrowserTestPanel connectionId={connectionId} revisionId={revisionId} startUrl={values.startUrl ?? ''} pollMs={pollMs} intro={card.test.description} />;
  }
  if (card.test?.kind === 'relationalTest') {
    return (
      <div className="flex flex-col gap-3" data-testid="test-step">
        <RelationalTestPanel connectionId={connectionId} pollMs={pollMs} intro={card.test.description} scopeName={values.scope} beforeRun={beforeRun} />
        <p className="text-xs text-ink-muted">Nothing is changed in the database. You can skip this step and test later from the connection's Test tab.</p>
      </div>
    );
  }
  if (card.test?.kind === 'mailboxTest') {
    return (
      <div className="flex flex-col gap-3" data-testid="test-step">
        <MailboxTestPanel connectionId={connectionId} pollMs={pollMs} intro={card.test.description} scopeName={values.scope} beforeRun={beforeRun} />
        <p className="text-xs text-ink-muted">No message is read or changed. You can skip this step and test later from the connection's Test tab.</p>
      </div>
    );
  }
  const scope = (values.scope ?? '').trim() || null;
  const path = (values.testPath ?? '').trim();
  return (
    <div className="flex flex-col gap-3" data-testid="test-step">
      <p className="text-sm text-ink-soft">{card.test?.description ?? 'The platform checks that it can reach this connection.'}</p>
      <p className="text-xs text-ink-muted">
        {path !== '' ? `It will send one read-only GET to ${path} under the base URL.` : 'It will check the base URL itself.'} Nothing is changed in the service. You can skip this step and test later.
      </p>
      <div>
        <Button variant="primary" disabled={job.running || prep.preparing} onClick={() => void prep.run(() => job.start(connectionId, testRequestFor(card, values, revisionId)))}>
          {job.running || prep.preparing ? 'Testing...' : 'Run test'}
        </Button>
      </div>
      {prep.prepFailure && <FailureAlert failure={prep.prepFailure} />}
      {job.failure && <FailureAlert failure={job.failure} />}
      <DraftTestResult test={job.test} scope={scope} />
    </div>
  );
}
