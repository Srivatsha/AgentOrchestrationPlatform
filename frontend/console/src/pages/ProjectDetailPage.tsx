/**
 * File: ProjectDetailPage.tsx
 * Added 2026-10-30 (flat project scoping), per the user's own request: "Assets, Queues, Runs
 * should all be a horizontal tabs inside the Project. Each Project can have its own assets,
 * queues and runs." A Workflows tab is included too (not explicitly named in that request, but
 * necessary to make "multiple workflows inside the project" real - see
 * ProjectWorkflowsTab.tsx's own header for why there was previously no way to create one at all).
 * Reuses the existing AssetsPage/QueuesPage/RunListPage components (each now takes an optional
 * `projectId` prop - see their own headers) rather than duplicating their list/create markup.
 */
import { useState } from 'react';
import { useParams } from 'react-router-dom';
import { useProjects } from '../hooks/useProjects';
import { AssetsPage } from './AssetsPage';
import { QueuesPage } from './QueuesPage';
import { RunListPage } from './RunListPage';
import { ProjectWorkflowsTab } from '../studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab';

type TabKey = 'workflows' | 'assets' | 'queues' | 'runs';

const TABS: ReadonlyArray<{ key: TabKey; label: string }> = [
  { key: 'workflows', label: 'Workflows' },
  { key: 'assets', label: 'Assets' },
  { key: 'queues', label: 'Queues' },
  { key: 'runs', label: 'Runs' },
];

/** Renders one project's detail screen: name/description header plus horizontal Workflows/Assets/Queues/Runs tabs, each scoped to this project's id. */
export function ProjectDetailPage() {
  const { projectId } = useParams<{ projectId: string }>();
  const { projects, isLoading } = useProjects();
  const [activeTab, setActiveTab] = useState<TabKey>('workflows');

  const project = projects.find((p) => p.projectId === projectId);

  if (!projectId) {
    return <p className="text-sm text-danger">No project id in the URL.</p>;
  }

  return (
    <div className="flex flex-col gap-4">
      <div>
        <h1 className="font-display text-xl font-semibold text-ink">
          {isLoading ? 'Loading…' : (project?.name ?? 'Unknown project')}
        </h1>
        {project?.description && <p className="text-sm text-ink-soft">{project.description}</p>}
      </div>

      <div className="border-b border-line">
        <nav className="flex gap-1" aria-label="Project sections">
          {TABS.map((tab) => (
            <button
              key={tab.key}
              type="button"
              onClick={() => setActiveTab(tab.key)}
              aria-current={activeTab === tab.key ? 'page' : undefined}
              className={`px-3 py-2 text-sm font-medium border-b-2 -mb-px ${
                activeTab === tab.key
                  ? 'border-accent text-accent'
                  : 'border-transparent text-ink-soft hover:text-ink hover:border-line'
              }`}
            >
              {tab.label}
            </button>
          ))}
        </nav>
      </div>

      {activeTab === 'workflows' && <ProjectWorkflowsTab projectId={projectId} />}
      {activeTab === 'assets' && <AssetsPage projectId={projectId} />}
      {activeTab === 'queues' && <QueuesPage projectId={projectId} />}
      {activeTab === 'runs' && <RunListPage projectId={projectId} />}
    </div>
  );
}
