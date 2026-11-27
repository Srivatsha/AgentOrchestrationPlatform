/**
 * File: LinkRowActions.tsx
 * Added 2026-11-26 (build-project-connections A8). The action buttons of one project link row, shared by a connection's Projects tab
 * and a project's Connections tab so both behave the same: Change login and Change data (open the Link flow with the current values),
 * Review (open the approval panel for the open change; only for people who may approve), Withdraw (confirmed) and Remove (confirmed).
 * Each button shows only when the server said the caller may do it (`canChange`, `canWithdraw`, `canRemove`); the server re-checks.
 * Removing a link takes access away at once: runs that start afterwards fail at the step with a plain message, so the confirmation
 * says so. Every refusal is shown in the server's plain words under the buttons.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { LinkConnection, ProjectLinkRow } from '@/shared/api/IProjectLinksClient';
import { Button } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { LinkApprovalDialog } from './LinkApprovalPanel';
import { LinkProjectDialog } from './LinkProjectDialog';
import { OUTSIDE_PROJECT_LABEL, describeLinkFailure } from './linkWords';

/** Which confirmation is open. */
type Confirm = 'remove' | 'withdraw';

/**
 * The buttons of one link row and the dialogs they open.
 * @param props The row, its connection, whether the caller may approve and the callback after a change.
 * @returns A group of buttons (empty when nothing applies) plus the open dialog.
 * @remarks
 * Steps:
 * 1. Show each button only when the row says the caller may; Review also needs `canReview` and an open change.
 * 2. Change login and Change data open the Link flow in change mode; its submission calls `onChanged` with a plain sentence.
 * 3. Withdraw and Remove ask first; on success call `onChanged`, on a refusal show the server's sentence.
 */
export function LinkRowActions({ row, connection, canReview, onChanged }: { row: ProjectLinkRow; connection: LinkConnection; canReview: boolean; onChanged(message: string): void }) {
  const { projectLinksClient } = useClients();
  const [flow, setFlow] = useState<'login' | 'data' | null>(null);
  const [confirm, setConfirm] = useState<Confirm | null>(null);
  const [review, setReview] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const projectName = row.project?.name ?? OUTSIDE_PROJECT_LABEL;
  const label = `${projectName} and ${connection.name}`;

  /**
   * Withdraws the open change or removes the link.
   * @remarks Steps: close the confirmation; call the client; on success tell the caller in words; on a refusal keep the server's sentence under the buttons.
   */
  async function run(kind: Confirm) {
    setBusy(true);
    setFailure(null);
    try {
      if (kind === 'withdraw' && row.pendingRevisionId) await projectLinksClient.withdraw(row.pendingRevisionId);
      else if (kind === 'remove') await projectLinksClient.remove(row.linkId);
      setConfirm(null);
      onChanged(kind === 'withdraw' ? `The request for ${label} was withdrawn.` : `The link between ${label} was removed. Runs that start now fail at the step.`);
    } catch (e) {
      setConfirm(null);
      setFailure(describeLinkFailure(e, kind === 'withdraw' ? 'withdraw this request' : 'remove this link'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-col items-end gap-1">
      <div className="flex flex-wrap items-center justify-end gap-1">
        {canReview && row.pendingRevisionId && (
          <Button size="sm" aria-label={`Review the request for ${label}`} onClick={() => setReview(true)}>
            Review
          </Button>
        )}
        {row.canChange && (
          <>
            <Button size="sm" aria-label={`Change login for ${label}`} onClick={() => setFlow('login')}>
              Change login
            </Button>
            <Button size="sm" aria-label={`Change data for ${label}`} onClick={() => setFlow('data')}>
              Change data
            </Button>
          </>
        )}
        {row.canWithdraw && row.pendingRevisionId && (
          <Button size="sm" aria-label={`Withdraw the request for ${label}`} onClick={() => setConfirm('withdraw')}>
            Withdraw
          </Button>
        )}
        {row.canRemove && (
          <Button size="sm" variant="danger-text" aria-label={`Remove the link for ${label}`} onClick={() => setConfirm('remove')}>
            Remove
          </Button>
        )}
      </div>
      {failure && (
        <p role="alert" className="max-w-xs text-right text-xs text-danger" data-testid="link-action-failure">
          {failure}
        </p>
      )}

      {flow && (
        <LinkProjectDialog
          mode="change"
          focus={flow}
          connection={connection}
          project={row.project}
          existing={row}
          onClose={() => setFlow(null)}
          onSubmitted={(m) => {
            setFlow(null);
            onChanged(m);
          }}
        />
      )}
      {review && row.pendingRevisionId && (
        <LinkApprovalDialog
          revisionId={row.pendingRevisionId}
          onClose={() => setReview(false)}
          onDecided={(m) => {
            setReview(false);
            onChanged(m);
          }}
        />
      )}
      {confirm === 'remove' && (
        <ConfirmDialog title="Remove link" confirmLabel="Remove" tone="danger" busy={busy} onCancel={() => setConfirm(null)} onConfirm={() => void run('remove')}>
          {`Remove the link between ${projectName} and ${connection.name}? ${projectName} can no longer use this connection: runs that start after this fail at the step. A waiting request for it is withdrawn. Nothing changes for other projects, and the login itself is not deleted.`}
        </ConfirmDialog>
      )}
      {confirm === 'withdraw' && (
        <ConfirmDialog title="Withdraw request" confirmLabel="Withdraw" busy={busy} onCancel={() => setConfirm(null)} onConfirm={() => void run('withdraw')}>
          {`Withdraw the waiting request for ${projectName} and ${connection.name}? ${row.status === 'WaitingForApproval' ? 'The link is removed, so a new request can be made.' : 'The current login and data stay in force.'}`}
        </ConfirmDialog>
      )}
    </div>
  );
}
