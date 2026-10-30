/**
 * File: ProjectsPage.tsx
 * The Projects module: list/create/archive, against the real build-projects-service (Tier 4)
 * endpoints. Create/Archive are server-authoritative -- a caller lacking `projects.manage` gets a
 * real 403 from the server, surfaced here as an error state, never silently hidden client-side.
 *
 * Redesigned 2026-10-30 per the user's own feedback on the first cut of this page: "Grid is not
 * necessary, turn the metadata as cards above the tabs, have first project selected and display
 * the details." This replaces the old create/archive-only table (which pushed project detail onto
 * a separate `/projects/:projectId` route, ProjectDetailPage.tsx, now folded into this file and
 * deleted) with one page: a row of compact project cards for picking a project (first one
 * auto-selected), and the selected project's Workflows/Assets/Queues/Runs tabs rendered directly
 * below. Still answers to both `/projects` and `/projects/:projectId` (the latter for direct
 * links/bookmarks - see router.tsx) through the same component.
 */
import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useProjects } from '../hooks/useProjects';
import { useClients } from '../clients/ClientProvider';
import { useSelectedProject } from '../projects/ProjectContext';
import { Dialog } from '../components/Dialog';
import { IconArchive, IconPlus, IconProjects } from '../components/icons';
import { ApiError } from '../api/errors';
import { AssetsPage } from './AssetsPage';
import { QueuesPage } from './QueuesPage';
import { RunListPage } from './RunListPage';
import { ProjectWorkflowsTab } from '../studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab';

function formatDate(iso: string): string {
  return new Date(iso).toLocaleString();
}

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
  const { setSelectedProjectId: setGlobalSelectedProjectId } = useSelectedProject();

  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [archivingId, setArchivingId] = useState<string | null>(null);
  const [selectedProjectId, setSelectedProjectIdState] = useState<string | null>(routeProjectId ?? null);
  const [activeTab, setActiveTab] = useState<TabKey>('workflows');

  const active = projects.filter((p) => p.statusCode === 'Active');

  // Selection priority: an explicit `/projects/:projectId` route param always wins; otherwise,
  // once the list has loaded, default to the first active project so there is never an
  // empty-feeling page when projects already exist. Either way, the global SelectedProjectContext
  // is kept in sync too, so the top-right dropdown always agrees with which card is highlighted
  // here - never "No project selected" while a card clearly is.
  useEffect(() => {
    if (routeProjectId) {
      setSelectedProjectIdState(routeProjectId);
      setGlobalSelectedProjectId(routeProjectId);
    } else if (!selectedProjectId && active.length > 0) {
      setSelectedProjectIdState(active[0].projectId);
      setGlobalSelectedProjectId(active[0].projectId);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [routeProjectId, active.length]);

  function selectProject(projectId: string) {
    setSelectedProjectIdState(projectId);
    setGlobalSelectedProjectId(projectId);
    setActiveTab('workflows');
    navigate(`/projects/${projectId}`, { replace: true });
  }

  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      const { projectId } = await projectClient.createProject(name.trim(), description.trim() || null);
      setShowCreate(false);
      setName('');
      setDescription('');
      refresh();
      selectProject(projectId);
    } catch (e) {
      setFormError(e instanceof ApiError ? e.message : 'Failed to create project.');
    } finally {
      setSubmitting(false);
    }
  }

  async function handleArchive(projectId: string) {
    setArchivingId(projectId);
    try {
      await projectClient.archiveProject(projectId);
      if (selectedProjectId === projectId) {
        setSelectedProjectIdState(null);
      }
      refresh();
    } finally {
      setArchivingId(null);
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

      {active.length > 0 && (
        <div className="flex flex-wrap gap-3">
          {active.map((p) => {
            const isSelected = selectedProjectId === p.projectId;
            return (
              <div
                key={p.projectId}
                role="button"
                tabIndex={0}
                onClick={() => selectProject(p.projectId)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    selectProject(p.projectId);
                  }
                }}
                className={`w-64 flex-shrink-0 cursor-pointer rounded-md border p-3 text-left transition-colors ${
                  isSelected ? 'border-accent bg-accent-tint' : 'border-line bg-surface hover:bg-surface-2'
                }`}
              >
                <div className="flex items-start justify-between gap-2">
                  <span className={`font-medium ${isSelected ? 'text-accent' : 'text-ink'}`}>{p.name}</span>
                  <button
                    type="button"
                    onClick={(e) => {
                      e.stopPropagation();
                      void handleArchive(p.projectId);
                    }}
                    disabled={archivingId === p.projectId}
                    title="Archive"
                    aria-label={`Archive ${p.name}`}
                    className="flex-shrink-0 text-ink-muted hover:text-danger"
                  >
                    <IconArchive size={14} />
                  </button>
                </div>
                <p className="mt-1 truncate text-xs text-ink-soft">{p.description || 'No description'}</p>
                <p className="mt-1 text-[11px] text-ink-muted">{formatDate(p.createdAt)}</p>
              </div>
            );
          })}
        </div>
      )}

      {selectedProject && (
        <>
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
