// File: DeleteWorkflowDialog.tsx
// The confirm step for deleting a workflow, shared by a Project's Workflows tab and Studio's left
// panel so both promise the same thing. The wording states what the Registry actually does: the
// workflow stops being usable, but history stays (see IWorkflowDefinitionStore.DeleteAsync). There
// is no restore in the app, so this says so rather than implying an undo.

import { useState } from 'react';
import { Dialog } from '../../../components/Dialog';
import { ApiError } from '../../../api/errors';
import type { IWorkflowDefinitionClient, WorkflowDefinitionSummary } from '../../api/workflowDefinitionClient';

/** Props for the dialog. */
export interface DeleteWorkflowDialogProps {
  readonly workflow: Pick<WorkflowDefinitionSummary, 'workflowId' | 'name'>;
  readonly client: Pick<IWorkflowDefinitionClient, 'deleteWorkflow'>;
  readonly onClose: () => void;
  /** Called once the workflow is really gone, so the caller can refresh its list. */
  readonly onDeleted: (workflowId: string) => void;
}

/** Asks for confirmation, then deletes. A failure stays in the dialog so it can be read and retried. */
export function DeleteWorkflowDialog({ workflow, client, onClose, onDeleted }: DeleteWorkflowDialogProps) {
  const [error, setError] = useState<string | null>(null);
  const [deleting, setDeleting] = useState(false);

  /** Deletes after the explicit confirm. A 404 counts as done, and a real failure stays on screen for a retry. */
  async function handleDelete() {
    setError(null);
    setDeleting(true);
    try {
      await client.deleteWorkflow(workflow.workflowId);
      onDeleted(workflow.workflowId);
    } catch (e) {
      // A 404 means someone else already deleted it: the goal is met, so treat it as done.
      if (e instanceof ApiError && e.status === 404) {
        onDeleted(workflow.workflowId);
        return;
      }
      setError(e instanceof ApiError ? e.message : 'Failed to delete workflow.');
      setDeleting(false);
    }
  }

  return (
    <Dialog title="Delete workflow" onClose={onClose}>
      <div className="flex flex-col gap-3">
        <p className="text-sm text-ink">
          Delete <span className="font-semibold">{workflow.name}</span>?
        </p>
        <ul className="list-disc pl-5 text-sm text-ink-soft">
          <li>It can no longer be opened or started, and its schedules and webhooks stop.</li>
          <li>Runs already in progress will finish. Run and promotion history is kept.</li>
          <li>You can't restore it from the app. Its name becomes available again.</li>
        </ul>
        {error && (
          <p className="text-sm text-danger" role="alert">
            {error}
          </p>
        )}
        <div className="flex justify-end gap-2 pt-1">
          <button type="button" className="btn-secondary" onClick={onClose} disabled={deleting}>
            Cancel
          </button>
          <button
            type="button"
            className="rounded-sm border border-danger bg-surface px-3 py-1 text-sm text-danger disabled:opacity-50"
            onClick={() => void handleDelete()}
            disabled={deleting}
            data-testid="confirm-delete-workflow"
          >
            {deleting ? 'Deleting…' : 'Delete workflow'}
          </button>
        </div>
      </div>
    </Dialog>
  );
}
