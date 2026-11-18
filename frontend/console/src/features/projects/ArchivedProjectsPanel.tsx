/**
 * File: ArchivedProjectsPanel.tsx
 * Added 2026-11-13 (build-admin-users). Lists archived projects (all of them for an Admin, the caller's own
 * for an owner: the server decides) with a Restore action. Restore asks for confirmation like archive does,
 * with the default (non-danger) tone because restoring destroys nothing. A server 403 or 404 on restore shows
 * as an error alert and the project stays listed, never a false success.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Button, EmptyState, Pager, usePaging } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconArchive } from '@/shared/ui/icons';
import { ApiError } from '@/shared/api/errors';
import { useCanDo } from '@/features/auth/permissionMatrix';
import type { ProjectSummary } from '@/shared/api/IProjectClient';

/**
 * The archived-projects panel.
 * @param onRestored Called after the server accepted a restore, so the active list can reload.
 * @remarks
 * Steps:
 * 1. Load the archived projects the server returns for this caller.
 * 2. Show a table (paged client-side with the shared Pager), or an empty state when there are none.
 * 3. Restore (shown only with `project.restore`) opens a confirmation; confirming calls the server.
 * 4. On success reload both lists; on failure show the reason and keep the row.
 */
export function ArchivedProjectsPanel({ onRestored }: { onRestored(): void }) {
  const { projectClient } = useClients();
  const canRestore = useCanDo('project.restore');
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const paging = usePaging(projects.length, { paramPrefix: 'archived-' });
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<ProjectSummary | null>(null);
  const [busy, setBusy] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setLoadError(null);
    projectClient
      .listArchivedProjects()
      .then((r) => {
        if (!cancelled) setProjects(r);
      })
      .catch((e: unknown) => {
        if (!cancelled) setLoadError(e instanceof ApiError ? e.message : 'Failed to load archived projects.');
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [projectClient, reload]);

  const refresh = useCallback(() => setReload((n) => n + 1), []);

  /** Restores the confirmed project; the server's answer decides success. */
  async function handleRestore(project: ProjectSummary) {
    setBusy(true);
    setActionError(null);
    try {
      await projectClient.restoreProject(project.projectId);
      refresh();
      onRestored();
    } catch (e) {
      setActionError(
        e instanceof ApiError && e.status === 403
          ? 'Could not restore the project: only an Admin or an owner of the project can restore it.'
          : `Could not restore the project: ${e instanceof ApiError ? e.message : 'the request failed.'}`,
      );
    } finally {
      setBusy(false);
      setConfirm(null);
    }
  }

  return (
    <section aria-label="Archived projects" className="flex flex-col gap-3">
      <h2 className="font-display text-base font-semibold text-ink">Archived projects</h2>
      {isLoading && <p className="text-sm text-ink-soft">Loading archived projects…</p>}
      {loadError && (
        <p className="text-sm text-danger" role="alert">
          {loadError}
        </p>
      )}
      {actionError && (
        <p className="text-sm text-danger" role="alert">
          {actionError}
        </p>
      )}
      {!isLoading && !loadError && projects.length === 0 && (
        <EmptyState icon={<IconArchive size={28} />} title="No archived projects" description="Projects you archive appear here, and can be restored." />
      )}
      {!isLoading && !loadError && projects.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Archived projects</caption>
            <thead>
              <tr>
                <th scope="col">Project</th>
                <th scope="col">Description</th>
                {canRestore && <th scope="col">Actions</th>}
              </tr>
            </thead>
            <tbody>
              {paging.slice(projects).map((p) => (
                <tr key={p.projectId}>
                  <td className="font-medium text-ink">{p.name}</td>
                  <td className="text-ink-soft">{p.description ?? ''}</td>
                  {canRestore && (
                    <td>
                      <Button size="sm" aria-label={`Restore ${p.name}`} disabled={busy} onClick={() => setConfirm(p)}>
                        Restore
                      </Button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
          <Pager paging={paging} label="Archived projects pages" className="border-t border-line px-3" />
        </div>
      )}
      {confirm && (
        <ConfirmDialog title="Restore project" confirmLabel="Restore" busy={busy} onConfirm={() => handleRestore(confirm)} onCancel={() => setConfirm(null)}>
          Restore <strong className="text-ink">{confirm.name}</strong>? It returns to the project list and can be selected again. Its workflows, assets and
          queues were never deleted.
        </ConfirmDialog>
      )}
    </section>
  );
}
