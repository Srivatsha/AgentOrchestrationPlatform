/**
 * File: ProjectsPage.tsx
 * The Projects module: list/create/archive, against the real build-projects-service (Tier 4)
 * endpoints. Create/Archive are server-authoritative -- a caller lacking `projects.manage` gets a
 * real 403 from the server, surfaced here as an error state, never silently hidden client-side.
 */
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useProjects } from '../hooks/useProjects';
import { useClients } from '../clients/ClientProvider';
import { Dialog } from '../components/Dialog';
import { IconArchive, IconPlus, IconProjects } from '../components/icons';
import { ApiError } from '../api/errors';

function formatDate(iso: string): string {
  return new Date(iso).toLocaleString();
}

export function ProjectsPage() {
  const { projects, isLoading, error, refresh } = useProjects();
  const { projectClient } = useClients();
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [archivingId, setArchivingId] = useState<string | null>(null);

  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      await projectClient.createProject(name.trim(), description.trim() || null);
      setShowCreate(false);
      setName('');
      setDescription('');
      refresh();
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
      refresh();
    } finally {
      setArchivingId(null);
    }
  }

  const active = projects.filter((p) => p.statusCode === 'Active');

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
        <div className="overflow-hidden rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Active projects for the current tenant</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Description</th>
                <th scope="col">Created</th>
                <th scope="col" aria-label="Actions" />
              </tr>
            </thead>
            <tbody>
              {active.map((p) => (
                <tr key={p.projectId}>
                  <td className="font-medium text-ink">
                    <Link to={`/projects/${p.projectId}`} className="hover:text-accent hover:underline">
                      {p.name}
                    </Link>
                  </td>
                  <td className="text-ink-soft">{p.description || '—'}</td>
                  <td className="text-ink-soft">{formatDate(p.createdAt)}</td>
                  <td>
                    <button
                      type="button"
                      onClick={() => handleArchive(p.projectId)}
                      disabled={archivingId === p.projectId}
                      className="btn-danger-text"
                    >
                      <IconArchive size={14} />
                      {archivingId === p.projectId ? 'Archiving…' : 'Archive'}
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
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
