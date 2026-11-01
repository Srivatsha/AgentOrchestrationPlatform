// File: StudioResourcesPanel.tsx
// Added 2026-10-30 (Workflow Studio UX pass), replacing WorkflowStudioPage's old left pane (a
// Projects nav list plus a raw workflow-id text box - now redundant, per the user's own feedback:
// "Remove the inner left pane, since project selection is available on top"). This is a different
// pane for a different job, per the user's own follow-up request: "All Project resources should be
// available in studio during design, assets, queues etc" - a read-only browser of the SELECTED
// project's (SelectedProjectContext, the same top-right dropdown) own Workflows/Assets/Queues, so
// an author can see what already exists to reference (an asset name, a queue name) or switch which
// workflow they're editing, without leaving Studio. Management (create/delete) stays on the
// Project page's own tabs - this panel is read-only by design, a reference surface, not a second
// place to manage these resources from.

import { useState } from 'react';
import { useAssets } from '../../../hooks/useAssets';
import { useQueues } from '../../../hooks/useQueues';
import { IconAssets, IconLock, IconProjects, IconQueues, IconStudio } from '../../../components/icons';
import { useWorkflowDefinitions } from '../../state/useWorkflowDefinitions';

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

/** The left pane: a read-only browser of the selected project's own Workflows/Assets/Queues. */
export function StudioResourcesPanel({ selectedProjectId, currentWorkflowId, onOpenWorkflow }: StudioResourcesPanelProps) {
  const [activeTab, setActiveTab] = useState<ResourceTab>('workflows');

  const { workflows, isLoading: workflowsLoading } = useWorkflowDefinitions(selectedProjectId);
  const { assets, isLoading: assetsLoading } = useAssets(selectedProjectId);
  const { queues, isLoading: queuesLoading } = useQueues(selectedProjectId);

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

      <div className="flex-1 min-h-0 overflow-y-auto p-2">
        {activeTab === 'workflows' && (
          <div className="flex flex-col gap-1">
            {workflowsLoading && <p className="px-2 text-xs text-ink-soft">Loading…</p>}
            {!workflowsLoading && workflows.length === 0 && <p className="px-2 text-xs text-ink-soft">No workflows yet in this project.</p>}
            {workflows.map((w) => (
              <button
                key={w.workflowId}
                type="button"
                onClick={() => onOpenWorkflow(w.workflowId)}
                className={`flex items-center gap-2 rounded-sm px-2 py-1.5 text-left text-xs ${
                  w.workflowId === currentWorkflowId ? 'bg-accent-tint text-accent' : 'text-ink hover:bg-surface'
                }`}
              >
                <IconStudio size={13} className="flex-shrink-0" />
                <span className="truncate">{w.name}</span>
              </button>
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
    </aside>
  );
}
