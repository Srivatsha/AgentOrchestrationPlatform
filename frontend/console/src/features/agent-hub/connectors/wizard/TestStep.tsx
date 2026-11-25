/**
 * File: TestStep.tsx
 * Added 2026-11-19 (build-connection-wizard). Step 3 of the wizard: ask the Runner to test the saved Draft with a
 * plain-language result. The test is one read-only request (or a reachability check) sent from the execution zone, never
 * from this page. The result says what happened in words, says exactly when the credential was NOT sent because the
 * revision is not submitted for approval or the credential is approved for a different server, shows a short redacted preview, and has its own sentence for the rate
 * limit. Testing is optional: the user can go on without it. A SQL Server type (test kind `relationalTest`) shows the relational
 * test panel instead: a Runner job with the vault login, worded per outcome code with the login's warnings (part B).
 */
import { Button } from '@/shared/ui';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { FailureAlert } from '../connectorDisplay';
import { DraftTestResult } from './DraftTestResult';
import { MailboxTestPanel } from './MailboxPanels';
import { RelationalTestPanel } from './RelationalTestPanel';
import { testRequestFor, type DetailsValues } from './wizardModel';
import { useTestJob } from './useTestJob';

/**
 * The Test step.
 * @param props The type card, the Details values, the saved connection and revision ids, and the poll interval (tests shorten it).
 * @returns The explanation, the Run test button, the progress or result and any refusal.
 * @remarks Steps: Run test posts a reachability or test-request job for the saved Draft; the hook polls it; the result component words the outcome, the credential sentence and the preview.
 */
export function TestStep({ card, values, connectionId, revisionId, pollMs }: { card: ConnectionTypeCard; values: DetailsValues; connectionId: string; revisionId: string; pollMs?: number }) {
  const job = useTestJob(pollMs);
  if (card.test?.kind === 'relationalTest') {
    return (
      <div className="flex flex-col gap-3" data-testid="test-step">
        <RelationalTestPanel connectionId={connectionId} pollMs={pollMs} intro={card.test.description} scopeName={values.scope} />
        <p className="text-xs text-ink-muted">Nothing is changed in the database. You can skip this step and test later from the connection's Test tab.</p>
      </div>
    );
  }
  if (card.test?.kind === 'mailboxTest') {
    return (
      <div className="flex flex-col gap-3" data-testid="test-step">
        <MailboxTestPanel connectionId={connectionId} pollMs={pollMs} intro={card.test.description} scopeName={values.scope} />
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
        <Button variant="primary" disabled={job.running} onClick={() => void job.start(connectionId, testRequestFor(card, values, revisionId))}>
          {job.running ? 'Testing...' : 'Run test'}
        </Button>
      </div>
      {job.failure && <FailureAlert failure={job.failure} />}
      <DraftTestResult test={job.test} scope={scope} />
    </div>
  );
}
