/**
 * File: ProjectsPage.tsx
 * The Projects module: list/create/archive, against the real build-projects-service (Tier 4)
 * endpoints. Create/Archive are server-authoritative -- a caller lacking `projects.manage` gets a
 * real 403 from the server, surfaced here as an error state, never silently hidden client-side.
 *
 * Redesigned 2026-10-30, twice, per the user's own feedback:
 * 1. First cut: a plain create/archive table linking out to a separate `/projects/:projectId`
 *    detail route.
 * 2. Replaced the table with a row of selectable project cards above the Workflows/Assets/Queues/
 *    Runs tabs (ProjectDetailPage.tsx folded in, deleted).
 * 3. This cut: "we dont need project selection cards, projects are already selectable in the
 *    dropdown" -- selection now comes entirely from the shared top-right `SelectedProjectContext`
 *    (ProjectDropdown.tsx), not a second, page-local picker. In place of the cards, this page shows
 *    the selected project's own all-time metrics (useProjectMetrics.ts - workflow count, run
 *    success/failure, asset count, queue item counts) as a `StatTile` row above the tabs.
 */
import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useProjects } from '../hooks/useProjects';
import { useProjectMetrics } from '../hooks/useProjectMetrics';
import { useClients } from '../clients/ClientProvider';
import { useSelectedProject } from '../projects/ProjectContext';
import { Dialog } from '../components/Dialog';
import { StatTile } from '../components/StatTile';
import { IconActivity, IconArchive, IconAssets, IconPlus, IconProjects, IconQueues, IconStudio } from '../components/icons';
import { ApiError } from '../api/errors';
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

export function ProjectsPage() {
  const { projectId: routeProjectId } = useParams<{ projectId?: string }>();
  const navigate = useNavigate();
  const { projects, isLoading, error, refresh } = useProjects();
  const { projectClient } = useClients();
  const { selectedProjectId, setSelectedProjectId } = useSelectedProject();
  const { metrics, isLoading: metricsLoading } = useProjectMetrics(selectedProjectId);

  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [archiving, setArchiving] = useState(false);
  const [activeTab, setActiveTab] = useState<TabKey>('workflows');

  const active = projects.filter((p) => p.statusCode === 'Active');

  // Selection priority: an explicit `/projects/:projectId` route param always wins (keeps direct
  // links working); otherwise, once the list has loaded, default to the first active project so
  // the page is never empty-feeling when projects already exist. Writes into the shared
  // SelectedProjectContext directly - there is no second, page-local selection state any more.
  useEffect(() => {
    if (routeProjectId) {
      setSelectedProjectId(routeProjectId);
    } else if (!selectedProjectId && active.length > 0) {
      setSelectedProjectId(active[0].projectId);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [routeProjectId, active.length]);

  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      const { projectId } = await projectClient.createProject(name.trim(), description.trim() || null);
      setShowCreate(false);
      setName('');
      setDescription('');
      refresh();
      setSelectedProjectId(projectId);
      setActiveTab('workflows');
      navigate(`/projects/${projectId}`, { replace: true });
    } catch (e) {
      setFormError(e instanceof ApiError ? e.message : 'Failed to create project.');
    } finally {
      setSubmitting(false);
    }
  }

  async function handleArchive(projectId: string) {
    setArchiving(true);
    try {
      await projectClient.archiveProject(projectId);
      if (selectedProjectId === projectId) {
        setSelectedProjectId(null);
      }
      refresh();
    } finally {
      setArchiving(false);
    }
  }

  const selectedProject = active.find((p) => p.projectId === selectedProjectId) ?? null;

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="font-display text-xl font-semibold text-ink">Projects</h1>
          <p className="text-sm text-ink-soft">Group workflows, queues, and assets under a project.</p>
        </div>
        <button type="button" onClick={() => setShowCreate(true)} className="btn-primary">
          <IconPlus size={16} />
          New project
        </button>
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading projects…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && active.length === 0 && (
        <div className="card flex flex-col items-center gap-2 py-10 text-center">
          <IconProjects size={28} className="text-ink-muted" />
          <p className="text-sm text-ink-soft">No projects yet. Create one to start grouping work.</p>
        </div>
      )}

      {!isLoading && !error && active.length > 0 && !selectedProject && (
        <p className="text-sm text-ink-soft">Select a project from the dropdown above.</p>
      )}

      {selectedProject && (
        <>
          <div className="flex items-center justify-between">
            <div>
              <h2 className="font-display text-lg font-semibold text-ink">{selectedProject.name}</h2>
              {selectedProject.description && <p className="text-sm text-ink-soft">{selectedProject.description}</p>}
            </div>
            <button type="button" onClick={() => handleArchive(selectedProject.projectId)} disabled={archiving} className="btn-danger-text">
              <IconArchive size={14} />
              {archiving ? 'Archiving…' : 'Archive project'}
            </button>
          </div>

          {metricsLoading && <p className="text-sm text-ink-soft">Loading metrics…</p>}
          {metrics && (
            <section aria-label="Project metrics" className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
              <StatTile label="Workflows" value={metrics.workflowCount} icon={<IconStudio size={18} />} />
              <StatTile
                label="Run success rate"
                value={metrics.runs.successRatePercent !== null ? `${metrics.runs.successRatePercent.toFixed(0)}%` : '—'}
                sub={`${metrics.runs.completed} succeeded · ${metrics.runs.failed} failed`}
                icon={<IconActivity size={18} />}
                tone={metrics.runs.successRatePercent === null ? 'default' : metrics.runs.successRatePercent >= 90 ? 'success' : 'warning'}
              />
              <StatTile label="Assets" value={metrics.assetCount} icon={<IconAssets size={18} />} />
              <StatTile
                label="Queue items"
                value={metrics.queueItems.newCount + metrics.queueItems.inProgressCount}
                sub={`${metrics.queueItems.successfulCount} done · ${metrics.queueItems.failedCount} failed`}
                icon={<IconQueues size={18} />}
                tone={metrics.queueItems.failedCount > 0 ? 'warning' : 'default'}
              />
            </section>
          )}

          <div className="border-b border-line">
            <nav className="flex gap-1" aria-label="Project sections">
              {TABS.map((tab) => (
                <button
                  key={tab.key}
                  type="button"
                  onClick={() => setActiveTab(tab.key)}
                  aria-current={activeTab === tab.key ? 'page' : undefined}
                  className={`-mb-px border-b-2 px-3 py-2 text-sm font-medium ${
                    activeTab === tab.key
                      ? 'border-accent text-accent'
                      : 'border-transparent text-ink-soft hover:border-line hover:text-ink'
                  }`}
                >
                  {tab.label}
                </button>
              ))}
            </nav>
          </div>

          {activeTab === 'workflows' && <ProjectWorkflowsTab projectId={selectedProject.projectId} />}
          {activeTab === 'assets' && <AssetsPage projectId={selectedProject.projectId} />}
          {activeTab === 'queues' && <QueuesPage projectId={selectedProject.projectId} />}
          {activeTab === 'runs' && <RunListPage projectId={selectedProject.projectId} />}
        </>
      )}

      {showCreate && (
        <Dialog title="New project" onClose={() => setShowCreate(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="project-name">
                Name
              </label>
              <input id="project-name" className="field-input" value={name} onChange={(e) => setName(e.target.value)} autoFocus />
            </div>
            <div>
              <label className="field-label" htmlFor="project-description">
                Description (optional)
              </label>
              <textarea
                id="project-description"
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
                {submitting ? 'Creating…' : 'Create project'}
              </button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
