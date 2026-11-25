/**
 * File: EarlySubmit.tsx
 * Added 2026-11-25 (build-destination-simplification). The "Submit for approval to test" block of the connection wizard's Test and
 * Discover steps. A credential goes only to the destination of a connection revision that was submitted for approval, so a Draft
 * gets its login for Test and Discover only after a submission. This block submits the saved Draft early (a SQL Server Draft
 * goes in with the pending_discovery placeholder; approval is refused until tables are chosen, and choosing tables supersedes the
 * submission so the user submits again from Review). It holds no secret: only the credential NAME is shown.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Alert, Button } from '@/shared/ui';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';

/**
 * The early-submit block.
 * @param props The saved connection id, the credential name, whether this type chooses tables later (SQL Server), whether the Draft was already submitted, and the callback after a submit.
 * @returns A short explanation and the button, or the confirmation once submitted.
 * @remarks Steps: explain the binding rule in one sentence; Submit for approval to test posts the submit for the saved Draft; a refusal is worded below the button; once submitted, say what the test and Discover may now use and what the approver sees.
 */
export function EarlySubmit({ connectionId, scope, choosesTablesLater, submitted, onSubmitted }: { connectionId: string; scope: string; choosesTablesLater: boolean; submitted: boolean; onSubmitted(): void }) {
  const { connectionWizardClient } = useClients();
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);

  /** Submits the saved Draft for approval so the credential can be used for testing at its own destination. */
  async function submit() {
    setBusy(true);
    setFailure(null);
    try {
      await connectionWizardClient.submit(connectionId);
      onSubmitted();
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'submit this connection'));
    } finally {
      setBusy(false);
    }
  }

  if (submitted) {
    return (
      <div data-testid="early-submit-done">
        <Alert tone="success" title="Submitted for approval">
          {`${scope} can now be used for Test and Discover, only at this connection's own destination. `}
          {choosesTablesLater ? 'The approver sees "Waiting for Discover" until you choose tables and submit again from Review.' : 'A second person can approve it now.'}
        </Alert>
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-2" data-testid="early-submit">
      <Alert tone="info" title="Test with the login">
        {`${scope} is sent only to the destination of a connection revision that was submitted for approval, and only to that destination. To test`}
        {choosesTablesLater ? ' and discover' : ''}
        {' with it before approval, submit this draft now.'}
        {choosesTablesLater ? ' You choose the tables afterwards and submit again.' : ''}
      </Alert>
      <div>
        <Button variant="secondary" disabled={busy} onClick={() => void submit()}>
          {busy ? 'Submitting...' : 'Submit for approval to test'}
        </Button>
      </div>
      {failure && <FailureAlert failure={failure} />}
    </div>
  );
}
