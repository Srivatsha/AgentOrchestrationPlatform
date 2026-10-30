// File: ProjectWorkflowsTab.tsx
// Added 2026-10-30 (flat project scoping). The "Workflows" tab inside a Project's detail page:
// lists workflow definitions scoped to this project, and is the one real entry point for creating
// a new one (previously there was no create path at all anywhere in the UI - see
// workflowDefinitionClient.ts's own header). "Open in Studio" navigates into Workflow Studio with
// ?workflowId= prefilled, which WorkflowStudioPage.tsx picks up on mount.

import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Dialog } from '../../../components/Dialog';
import { IconPlus, IconStudio } from '../../../components/icons';
import { ApiError } from '../../../api/errors';
import { useAuth } from '../../../auth/AuthContext';
import { useWorkflowDefinitions } from '../../state/useWorkflowDefinitions';
import { HttpWorkflowDefinitionClient } from '../../api/workflowDefinitionClient';

const client = new HttpWorkflowDefinitionClient();

function formatDate(iso: string): string {
  return new Date(iso).toLocaleString();
}

/** Props for the Workflows tab. */
export interface ProjectWorkflowsTabProps {
  readonly projectId: string;
}

/** Lists a project's workflow definitions and lets the user create a new one. */
export function ProjectWorkflowsTab({ projectId }: ProjectWorkflowsTabProps) {
  const { session } = useAuth();
  const navigate = useNavigate();
  const { workflows, isLoading, error, refresh } = useWorkflowDefinitions(projectId);
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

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

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <p className="text-sm text-ink-soft">Workflows authored and run under this project.</p>
        <button type="button" onClick={() => setShowCreate(true)} className="btn-primary">
          <IconPlus size={16} />
          New workflow
        </button>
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
                    <button
                      type="button"
                      onClick={() => navigate(`/workflow-studio?workflowId=${encodeURIComponent(w.workflowId)}`)}
                      className="btn-secondary px-2.5 py-1 text-xs flex items-center gap-1.5"
                    >
                      <IconStudio size={14} />
                      Open in Studio
                    </button>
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
    </div>
  );
}
