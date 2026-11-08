// File: ProjectWorkflowsTab.tsx
// Added 2026-10-30 (flat project scoping). The "Workflows" tab inside a Project's detail page:
// lists workflow definitions scoped to this project, and is the one real entry point for creating
// a new one (previously there was no create path at all anywhere in the UI - see
// workflowDefinitionClient.ts's own header). "Open in Studio" navigates into Workflow Studio with
// ?workflowId= prefilled, which WorkflowStudioPage.tsx picks up on mount.
//
// Added 2026-11-01 (Edit Workflow UX gap): an "Edit" action next to "Open in Studio", reusing this
// same file's own create-dialog shape (name + optional description, 409-name-conflict handling)
// against the new `IWorkflowDefinitionClient.updateWorkflow` - there was previously no way at all
// to fix a typo in a workflow's name/description.

import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Dialog } from '../../../components/Dialog';
import { IconEdit, IconPlus, IconStudio, IconTrash } from '../../../components/icons';
import { ApiError } from '../../../api/errors';
import { useAuth } from '../../../auth/AuthContext';
import { PERMISSIONS, useHasPermission } from '../../../auth/permissions';
import { useWorkflowDefinitions } from '../../state/useWorkflowDefinitions';
import { HttpWorkflowDefinitionClient, type WorkflowDefinitionSummary } from '../../api/workflowDefinitionClient';
import { DeleteWorkflowDialog } from '../DeleteWorkflow/DeleteWorkflowDialog';

const client = new HttpWorkflowDefinitionClient();

/** Formats a timestamp in the viewer's locale. */
function formatDate(iso: string): string {
  return new Date(iso).toLocaleString();
}

/** Props for the Workflows tab. */
export interface ProjectWorkflowsTabProps {
  readonly projectId: string;
}

/** Lists a project's workflow definitions and lets the user create or edit one. */
export function ProjectWorkflowsTab({ projectId }: ProjectWorkflowsTabProps) {
  const { session } = useAuth();
  // Creating, editing and deleting workflows need workflows.author (UX only; the Registry re-checks).
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  const navigate = useNavigate();
  const { workflows, isLoading, error, refresh } = useWorkflowDefinitions(projectId);
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const [editTarget, setEditTarget] = useState<WorkflowDefinitionSummary | null>(null);
  const [editName, setEditName] = useState('');
  const [editDescription, setEditDescription] = useState('');
  const [editFormError, setEditFormError] = useState<string | null>(null);
  const [editSubmitting, setEditSubmitting] = useState(false);

  const [deleteTarget, setDeleteTarget] = useState<WorkflowDefinitionSummary | null>(null);

  /** Creates the workflow and opens it in Studio, showing a name conflict plainly. */
  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      const createdBy = session?.userId ?? '';
      const { workflowId } = await client.createWorkflow(name.trim(), description.trim() || null, projectId, createdBy);
      setShowCreate(false);
      setName('');
      setDescription('');
      refresh();
      navigate(`/workflow-studio?workflowId=${encodeURIComponent(workflowId)}`);
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        setFormError(`A workflow named "${name}" already exists.`);
      } else {
        setFormError(e instanceof ApiError ? e.message : 'Failed to create workflow.');
      }
    } finally {
      setSubmitting(false);
    }
  }

  /** Opens the Edit dialog, pre-filled with the target workflow's current name/description. */
  function openEdit(workflow: WorkflowDefinitionSummary) {
    setEditTarget(workflow);
    setEditName(workflow.name);
    setEditDescription(workflow.description ?? '');
    setEditFormError(null);
  }

  /** Saves the new name and description, showing a name conflict plainly. */
  async function handleEditSave() {
    if (!editTarget) return;
    setEditFormError(null);
    setEditSubmitting(true);
    try {
      await client.updateWorkflow(editTarget.workflowId, editName.trim(), editDescription.trim() || null);
      setEditTarget(null);
      refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        setEditFormError(`A workflow named "${editName}" already exists.`);
      } else {
        setEditFormError(e instanceof ApiError ? e.message : 'Failed to update workflow.');
      }
    } finally {
      setEditSubmitting(false);
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <p className="text-sm text-ink-soft">Workflows authored and run under this project.</p>
        {canAuthor && (
          <button type="button" onClick={() => setShowCreate(true)} className="btn-primary">
            <IconPlus size={16} />
            New workflow
          </button>
        )}
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading workflows…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && workflows.length === 0 && (
        <div className="card flex flex-col items-center gap-2 py-10 text-center">
          <IconStudio size={28} className="text-ink-muted" />
          <p className="text-sm text-ink-soft">No workflows yet. Create one to start authoring in Studio.</p>
        </div>
      )}

      {workflows.length > 0 && (
        <div className="overflow-hidden rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Workflows for this project</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Description</th>
                <th scope="col">Created</th>
                <th scope="col" aria-label="Actions" />
              </tr>
            </thead>
            <tbody>
              {workflows.map((w) => (
                <tr key={w.workflowId}>
                  <td className="font-medium text-ink">{w.name}</td>
                  <td className="text-ink-soft">{w.description || '—'}</td>
                  <td className="text-ink-soft">{formatDate(w.createdAtUtc)}</td>
                  <td>
                    <div className="flex items-center gap-2">
                      <button
                        type="button"
                        onClick={() => navigate(`/workflow-studio?workflowId=${encodeURIComponent(w.workflowId)}`)}
                        className="btn-secondary px-2.5 py-1 text-xs flex items-center gap-1.5"
                      >
                        <IconStudio size={14} />
                        Open in Studio
                      </button>
                      {canAuthor && (
                      <button
                        type="button"
                        onClick={() => openEdit(w)}
                        className="btn-secondary px-2.5 py-1 text-xs flex items-center gap-1.5"
                        aria-label={`Edit ${w.name}`}
                      >
                        <IconEdit size={14} />
                        Edit
                      </button>
                      )}
                      {canAuthor && (
                      <button type="button" onClick={() => setDeleteTarget(w)} className="btn-danger-text flex items-center gap-1.5 text-xs" aria-label={`Delete ${w.name}`}>
                        <IconTrash size={14} />
                        Delete
                      </button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {showCreate && (
        <Dialog title="New workflow" onClose={() => setShowCreate(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="workflow-name">
                Name
              </label>
              <input id="workflow-name" className="field-input" value={name} onChange={(e) => setName(e.target.value)} autoFocus />
            </div>
            <div>
              <label className="field-label" htmlFor="workflow-description">
                Description (optional)
              </label>
              <textarea
                id="workflow-description"
                className="field-input"
                rows={2}
                value={description}
                onChange={(e) => setDescription(e.target.value)}
              />
            </div>
            {formError && (
              <p className="text-sm text-danger" role="alert">
                {formError}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <button type="button" className="btn-secondary" onClick={() => setShowCreate(false)}>
                Cancel
              </button>
              <button type="button" className="btn-primary" disabled={!name.trim() || submitting} onClick={handleCreate}>
                {submitting ? 'Creating…' : 'Create workflow'}
              </button>
            </div>
          </div>
        </Dialog>
      )}

      {deleteTarget && (
        <DeleteWorkflowDialog
          workflow={deleteTarget}
          client={client}
          onClose={() => setDeleteTarget(null)}
          onDeleted={() => {
            setDeleteTarget(null);
            refresh();
          }}
        />
      )}

      {editTarget && (
        <Dialog title="Edit workflow" onClose={() => setEditTarget(null)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="workflow-edit-name">
                Name
              </label>
              <input
                id="workflow-edit-name"
                className="field-input"
                value={editName}
                onChange={(e) => setEditName(e.target.value)}
                autoFocus
              />
            </div>
            <div>
              <label className="field-label" htmlFor="workflow-edit-description">
                Description (optional)
              </label>
              <textarea
                id="workflow-edit-description"
                className="field-input"
                rows={2}
                value={editDescription}
                onChange={(e) => setEditDescription(e.target.value)}
              />
            </div>
            {editFormError && (
              <p className="text-sm text-danger" role="alert">
                {editFormError}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <button type="button" className="btn-secondary" onClick={() => setEditTarget(null)}>
                Cancel
              </button>
              <button type="button" className="btn-primary" disabled={!editName.trim() || editSubmitting} onClick={handleEditSave}>
                {editSubmitting ? 'Saving…' : 'Save changes'}
              </button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
