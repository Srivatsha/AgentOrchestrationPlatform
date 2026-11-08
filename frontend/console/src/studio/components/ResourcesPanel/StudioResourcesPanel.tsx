// File: StudioResourcesPanel.tsx
// Added 2026-10-30 (Workflow Studio UX pass), replacing WorkflowStudioPage's old left pane (a
// Projects nav list plus a raw workflow-id text box - now redundant, per the user's own feedback:
// "Remove the inner left pane, since project selection is available on top"). This is a different
// pane for a different job, per the user's own follow-up request: "All Project resources should be
// available in studio during design, assets, queues etc" - a read-only browser of the SELECTED
// project's (SelectedProjectContext, the same top-right dropdown) own Workflows/Assets/Queues, so
// an author can see what already exists to reference (an asset name, a queue name) or switch which
// workflow they're editing, without leaving Studio.
//
// Updated 2026-11-01, per the user's own explicit scope change reversing the paragraph above:
// "+ New workflow" now lives here too, so an author never has to leave Studio to start a new one.
// This reuses ProjectWorkflowsTab.tsx's own HttpWorkflowDefinitionClient.createWorkflow + dialog
// shape (name + optional description, 409-name-conflict handling) rather than inventing a second
// creation flow - the only difference is that, since the author is already inside Studio, success
// updates the current page's own `?workflowId=` in place (via onOpenWorkflow) instead of navigating
// away and back through a Project's Workflows tab. Assets/Queues stay read-only by design - this
// panel is a reference surface for them, not a second place to manage them from.
//
// Workflows can also be deleted here. Deleting the one currently open clears the canvas (opening the
// empty id), because leaving it on screen would let autosave write to a workflow that no longer exists.

import { useState } from 'react';
import { useAssets } from '../../../hooks/useAssets';
import { useQueues } from '../../../hooks/useQueues';
import { Dialog } from '../../../components/Dialog';
import { useAuth } from '../../../auth/AuthContext';
import { PERMISSIONS, useHasPermission } from '../../../auth/permissions';
import { ApiError } from '../../../api/errors';
import { IconAssets, IconLock, IconPlus, IconProjects, IconQueues, IconStudio, IconTrash } from '../../../components/icons';
import { useWorkflowDefinitions } from '../../state/useWorkflowDefinitions';
import { HttpWorkflowDefinitionClient, type WorkflowDefinitionSummary } from '../../api/workflowDefinitionClient';
import { DeleteWorkflowDialog } from '../DeleteWorkflow/DeleteWorkflowDialog';

const client = new HttpWorkflowDefinitionClient();

type ResourceTab = 'workflows' | 'assets' | 'queues';

const TABS: ReadonlyArray<{ key: ResourceTab; label: string }> = [
  { key: 'workflows', label: 'Workflows' },
  { key: 'assets', label: 'Assets' },
  { key: 'queues', label: 'Queues' },
];

/** Props for the panel. */
export interface StudioResourcesPanelProps {
  readonly selectedProjectId: string | null;
  readonly currentWorkflowId: string;
  readonly onOpenWorkflow: (workflowId: string) => void;
}

/** The left pane: a read-only browser of the selected project's own Workflows/Assets/Queues, plus
 * a "+ New workflow" affordance on the Workflows tab (the one management action this panel
 * supports - see this file's own header for why). */
export function StudioResourcesPanel({ selectedProjectId, currentWorkflowId, onOpenWorkflow }: StudioResourcesPanelProps) {
  const { session } = useAuth();
  // Creating and deleting workflows need workflows.author (UX only; the Registry re-checks).
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  const [activeTab, setActiveTab] = useState<ResourceTab>('workflows');
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState<WorkflowDefinitionSummary | null>(null);

  const { workflows, isLoading: workflowsLoading, refresh: refreshWorkflows } = useWorkflowDefinitions(selectedProjectId);
  const { assets, isLoading: assetsLoading } = useAssets(selectedProjectId);
  const { queues, isLoading: queuesLoading } = useQueues(selectedProjectId);

  /** Creates the new workflow via the real HttpWorkflowDefinitionClient (same client/flow
   * ProjectWorkflowsTab.tsx's own "New workflow" dialog uses), then - since the author is already
   * inside Studio - opens it in place via onOpenWorkflow rather than navigating away and back. */
  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      const createdBy = session?.userId ?? '';
      const { workflowId } = await client.createWorkflow(name.trim(), description.trim() || null, selectedProjectId, createdBy);
      setShowCreate(false);
      setName('');
      setDescription('');
      refreshWorkflows();
      onOpenWorkflow(workflowId);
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

  if (!selectedProjectId) {
    return (
      <aside className="flex w-64 flex-shrink-0 flex-col items-center justify-center gap-2 border-r border-line bg-surface-2 p-4 text-center">
        <IconProjects size={24} className="text-ink-muted" />
        <p className="text-xs text-ink-soft">Select a project from the dropdown above to see its workflows, assets, and queues here.</p>
      </aside>
    );
  }

  return (
    // min-h-0 below is load-bearing - see WorkflowStudioChatPanel.tsx's own header for why a
    // flex-grow child needs it explicitly to scroll instead of growing its container (and the
    // whole page) to fit a long list.
    <aside className="flex w-64 flex-shrink-0 flex-col border-r border-line bg-surface-2 min-h-0">
      <nav className="flex flex-shrink-0 border-b border-line" aria-label="Project resources">
        {TABS.map((tab) => (
          <button
            key={tab.key}
            type="button"
            onClick={() => setActiveTab(tab.key)}
            aria-current={activeTab === tab.key ? 'page' : undefined}
            className={`flex-1 border-b-2 px-2 py-2 text-xs font-medium ${
              activeTab === tab.key ? 'border-accent text-accent' : 'border-transparent text-ink-soft hover:text-ink'
            }`}
          >
            {tab.label}
          </button>
        ))}
      </nav>

      {activeTab === 'workflows' && canAuthor && (
        <div className="flex-shrink-0 border-b border-line p-2">
          <button
            type="button"
            onClick={() => setShowCreate(true)}
            className="btn-secondary flex w-full items-center justify-center gap-1.5 px-2 py-1.5 text-xs"
          >
            <IconPlus size={14} />
            New workflow
          </button>
        </div>
      )}

      <div className="flex-1 min-h-0 overflow-y-auto p-2">
        {activeTab === 'workflows' && (
          <div className="flex flex-col gap-1">
            {workflowsLoading && <p className="px-2 text-xs text-ink-soft">Loading…</p>}
            {!workflowsLoading && workflows.length === 0 && <p className="px-2 text-xs text-ink-soft">No workflows yet in this project.</p>}
            {workflows.map((w) => (
              <div
                key={w.workflowId}
                className={`flex items-center rounded-sm ${w.workflowId === currentWorkflowId ? 'bg-accent-tint text-accent' : 'text-ink hover:bg-surface'}`}
              >
                <button type="button" onClick={() => onOpenWorkflow(w.workflowId)} className="flex min-w-0 flex-1 items-center gap-2 px-2 py-1.5 text-left text-xs">
                  <IconStudio size={13} className="flex-shrink-0" />
                  <span className="truncate">{w.name}</span>
                </button>
                {canAuthor && (
                <button
                  type="button"
                  onClick={() => setDeleteTarget(w)}
                  aria-label={`Delete ${w.name}`}
                  title={`Delete ${w.name}`}
                  className="flex-shrink-0 rounded-sm p-1 text-ink-muted hover:text-danger"
                >
                  <IconTrash size={13} />
                </button>
                )}
              </div>
            ))}
          </div>
        )}

        {activeTab === 'assets' && (
          <div className="flex flex-col gap-1">
            {assetsLoading && <p className="px-2 text-xs text-ink-soft">Loading…</p>}
            {!assetsLoading && assets.length === 0 && <p className="px-2 text-xs text-ink-soft">No assets yet in this project.</p>}
            {assets.map((a) => (
              <div key={a.name} className="flex items-start gap-2 rounded-sm px-2 py-1.5 text-xs text-ink">
                <IconAssets size={13} className="mt-0.5 flex-shrink-0 text-ink-muted" />
                <div className="min-w-0">
                  <div className="flex items-center gap-1 truncate font-medium">
                    {a.name}
                    {a.assetTypeName === 'Credential' && <IconLock size={10} className="flex-shrink-0 text-ink-muted" />}
                  </div>
                  <div className="text-[10px] text-ink-muted">{a.assetTypeName}</div>
                </div>
              </div>
            ))}
          </div>
        )}

        {activeTab === 'queues' && (
          <div className="flex flex-col gap-1">
            {queuesLoading && <p className="px-2 text-xs text-ink-soft">Loading…</p>}
            {!queuesLoading && queues.length === 0 && <p className="px-2 text-xs text-ink-soft">No queues yet in this project.</p>}
            {queues.map((q) => (
              <div key={q.queueId} className="flex items-start gap-2 rounded-sm px-2 py-1.5 text-xs text-ink">
                <IconQueues size={13} className="mt-0.5 flex-shrink-0 text-ink-muted" />
                <div className="min-w-0">
                  <div className="truncate font-medium">{q.name}</div>
                  <div className="text-[10px] text-ink-muted">
                    {q.newCount} new · {q.inProgressCount} in progress
                  </div>
                </div>
              </div>
            ))}
          </div>
        )}
      </div>

      {deleteTarget && (
        <DeleteWorkflowDialog
          workflow={deleteTarget}
          client={client}
          onClose={() => setDeleteTarget(null)}
          onDeleted={(deletedId) => {
            setDeleteTarget(null);
            refreshWorkflows();
            if (deletedId === currentWorkflowId) {
              onOpenWorkflow('');
            }
          }}
        />
      )}

      {showCreate && (
        <Dialog title="New workflow" onClose={() => setShowCreate(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="studio-new-workflow-name">
                Name
              </label>
              <input
                id="studio-new-workflow-name"
                className="field-input"
                value={name}
                onChange={(e) => setName(e.target.value)}
                autoFocus
              />
            </div>
            <div>
              <label className="field-label" htmlFor="studio-new-workflow-description">
                Description (optional)
              </label>
              <textarea
                id="studio-new-workflow-description"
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
    </aside>
  );
}
