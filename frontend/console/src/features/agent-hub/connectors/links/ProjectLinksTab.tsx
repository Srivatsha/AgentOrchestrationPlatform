/**
 * File: ProjectLinksTab.tsx
 * Added 2026-11-26 (build-project-connections A8). The connection's Projects tab: which projects may use this connection and the login
 * each one signs in with. A table of Project, Signs in with, Status and Actions (Change login, Change data, Review, Withdraw, Remove),
 * "+ Link a project", and the How it works box. "Workflows outside a project" is a row like any other. A link carried over from before
 * links existed is marked "carried over". A row's buttons show only what the server said the caller may do; a caller who may manage
 * but cannot reach a project sees its name and "Project login" with no buttons. The links load once in the page (so the tab can say
 * "Projects (N)") and reload after every change.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import type { LinkConnection, LinkProject, ProjectLinkRow } from '@/shared/api/IProjectLinksClient';
import { Alert, Button, StatusChip } from '@/shared/ui';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad, type HubLoad } from '../../useHubLoad';
import { LinkProjectDialog } from './LinkProjectDialog';
import { LinkRowActions } from './LinkRowActions';
import { OUTSIDE_PROJECT_LABEL, linkStatusWords, loginWords, dataScopeWords, mailPermissionWords } from './linkWords';

/**
 * Loads a connection's links for the page (the tab count and the tab share one load).
 * @param connectionId The connection.
 * @param enabled False for a caller who cannot see the tab: nothing is requested and the list is empty.
 * @returns The load state and a reload function.
 */
export function useConnectionLinks(connectionId: string, enabled: boolean): { state: HubLoad<ProjectLinkRow[]>; reload(): void } {
  const { projectLinksClient } = useClients();
  return useHubLoad(async () => (enabled ? projectLinksClient.listForConnection(connectionId) : []), [projectLinksClient, connectionId, enabled]);
}

/**
 * The Projects tab.
 * @param props The connection, whether it can take new links, the loaded links and the reload function.
 * @returns The table, the link button, the dialogs and the How it works box.
 * @remarks
 * Steps:
 * 1. Show the loaded rows; a failure is shown in words with a retry.
 * 2. "+ Link a project" (for people who may manage or publish, on an approved connection) reads the projects, then opens the Link flow with the projects not yet linked; a tenant Admin is also offered "Workflows outside a project" when it is not linked yet.
 * 3. Every row's buttons come from LinkRowActions; after any change the links reload and a sentence says what happened.
 */
export function ProjectLinksTab({
  connection,
  canLink,
  links,
  reload,
}: {
  connection: LinkConnection;
  canLink: boolean;
  links: HubLoad<ProjectLinkRow[]>;
  reload(): void;
}) {
  const { projectClient } = useClients();
  const canPublish = useHasPermission(PERMISSIONS.connectorsPublish);
  const isAdmin = useHasPermission(PERMISSIONS.personasManage);
  const [notice, setNotice] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [picking, setPicking] = useState<LinkProject[] | null>(null);
  const [loadingProjects, setLoadingProjects] = useState(false);

  /** Reads the projects and opens the Link flow with those not linked yet. */
  async function openLink() {
    setLoadingProjects(true);
    setProblem(null);
    try {
      const all = await projectClient.listProjects();
      const linked = new Set(rows.map((r) => r.project?.id).filter(Boolean));
      setPicking(all.filter((p) => p.statusCode === 'Active' && !linked.has(p.projectId)).map((p) => ({ id: p.projectId, name: p.name })));
    } catch {
      setProblem('The projects could not be read. Try again.');
    } finally {
      setLoadingProjects(false);
    }
  }

  if (links.status !== 'ready') {
    return <HubLoadNotice loading={links.status === 'loading'} error={links.status === 'error' ? links.error : null} noun="the projects" onRetry={reload} />;
  }
  const rows = links.data;
  const outsideLinked = rows.some((r) => r.project === null);

  return (
    <section aria-label="Projects" className="flex flex-col gap-4" data-testid="projects-tab">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="section-title">Projects that can use this connection</h3>
        {canLink && (
          <Button variant="primary" size="sm" disabled={loadingProjects} onClick={() => void openLink()}>
            + Link a project
          </Button>
        )}
      </div>
      {notice && <Alert tone="success">{notice}</Alert>}
      {problem && <Alert tone="warning">{problem}</Alert>}

      {rows.length === 0 ? (
        <p className="text-sm text-ink-soft" data-testid="no-links">
          No project can use this connection yet. A project that is not listed here cannot use it.
        </p>
      ) : (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Projects linked to this connection</caption>
            <thead>
              <tr>
                <th scope="col">Project</th>
                <th scope="col">Signs in with</th>
                <th scope="col">Status</th>
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => {
                const status = linkStatusWords(r.status);
                return (
                  <tr key={r.linkId} data-testid={`link-row-${r.project?.id ?? 'outside'}`}>
                    <td className="font-medium text-ink">
                      {r.project?.name ?? OUTSIDE_PROJECT_LABEL}
                      {r.origin === 'CarriedOver' && <span className="ml-2 rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs font-normal text-ink-soft">carried over</span>}
                    </td>
                    <td>
                      {loginWords(r.login)}
                      <span className="block text-xs text-ink-muted">{mailPermissionWords(connection.typeKey, r.allowSend) ?? dataScopeWords(r.dataScope, r.operationCount)}</span>
                    </td>
                    <td>
                      <StatusChip label={status.label} tone={status.tone} />
                    </td>
                    <td>
                      <LinkRowActions
                        row={r}
                        connection={connection}
                        canReview={canPublish}
                        onChanged={(m) => {
                          setNotice(m);
                          reload();
                        }}
                      />
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      <div className="rounded-md bg-section-head p-3 text-sm text-ink-soft" data-testid="how-it-works">
        <p className="text-xs font-semibold uppercase tracking-wide text-ink-muted">How it works</p>
        <ul className="mt-1 flex list-disc flex-col gap-1 pl-5">
          <li>The connection is the destination: one server and database, approved once.</li>
          <li>Each project that uses it picks its own login, a Credential asset. Workflows and agents name only the connection.</li>
          <li>A project that is not listed here cannot use this connection.</li>
          <li>Linking a project, or changing its login or data, is approved by a second person before runs can use it.</li>
        </ul>
      </div>

      {picking && (
        <LinkProjectDialog
          mode="create"
          connection={connection}
          chooseProjects={picking}
          allowOutside={isAdmin && !outsideLinked}
          onClose={() => setPicking(null)}
          onSubmitted={(m) => {
            setPicking(null);
            setNotice(m);
            reload();
          }}
        />
      )}
    </section>
  );
}
