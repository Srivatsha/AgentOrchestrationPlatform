/**
 * File: ProjectConnectionsTab.tsx
 * Added 2026-11-26 (build-project-connections A8). A project's Connections tab: the connections this project can use, the login (Credential
 * asset) each one signs in with, the approval state and what uses it (workflows, email intakes). "+ Use a connection" opens the same Link
 * flow as the connection's Projects tab with this project fixed and a picker of the connections not yet linked. A row's buttons come from
 * the server's `canChange`, `canWithdraw` and `canRemove`. The footer line says where connections are created and what is chosen here.
 * The links load in the page so the tab can say "Connections (N)" and reload after every change.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import type { LinkableConnection, ProjectSideLinkRow } from '@/shared/api/IProjectLinksClient';
import { Alert, Button, StatusChip } from '@/shared/ui';
import { HubLoadNotice } from '@/features/agent-hub/HubParts';
import { useHubLoad, type HubLoad } from '@/features/agent-hub/useHubLoad';
import { LinkProjectDialog } from '@/features/agent-hub/connectors/links/LinkProjectDialog';
import { LinkRowActions } from '@/features/agent-hub/connectors/links/LinkRowActions';
import { connectionTypeWords, describeLinkFailure, linkStatusWords, loginWords, mailPermissionWords } from '@/features/agent-hub/connectors/links/linkWords';

/**
 * Loads a project's links for the page (the tab count and the tab share one load).
 * @param projectId The project, or null when none is selected.
 * @returns The load state and a reload function.
 */
export function useProjectLinks(projectId: string | null): { state: HubLoad<ProjectSideLinkRow[]>; reload(): void } {
  const { projectLinksClient } = useClients();
  return useHubLoad(async () => (projectId ? projectLinksClient.listForProject(projectId) : []), [projectLinksClient, projectId]);
}

/**
 * Words what uses a link.
 * @param usedBy Workflow and intake counts.
 * @returns "2 workflows", "1 email intake", both joined, or "Not used yet".
 */
export function usedByWords(usedBy: { workflows: number; intakes: number }): string {
  const parts: string[] = [];
  if (usedBy.workflows > 0) parts.push(`${usedBy.workflows} ${usedBy.workflows === 1 ? 'workflow' : 'workflows'}`);
  if (usedBy.intakes > 0) parts.push(`${usedBy.intakes} email ${usedBy.intakes === 1 ? 'intake' : 'intakes'}`);
  return parts.length > 0 ? parts.join(', ') : 'Not used yet';
}

/**
 * The Connections tab of one project.
 * @param props The project, the loaded links and the reload function.
 * @returns The table, "+ Use a connection", the Link flow and the footer line.
 * @remarks
 * Steps:
 * 1. Show the loaded rows; a failure is shown in words with a retry.
 * 2. "+ Use a connection" reads the connections this project is not linked to yet (project admins; anyone else gets the server's plain refusal) and opens the Link flow with the project fixed.
 * 3. Row buttons come from LinkRowActions; after any change the links reload and a sentence says what happened.
 */
export function ProjectConnectionsTab({ project, links, reload }: { project: { id: string; name: string }; links: HubLoad<ProjectSideLinkRow[]>; reload(): void }) {
  const { projectLinksClient } = useClients();
  const canPublish = useHasPermission(PERMISSIONS.connectorsPublish);
  const [notice, setNotice] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [picking, setPicking] = useState<LinkableConnection[] | null>(null);
  const [loadingLinkable, setLoadingLinkable] = useState(false);

  /** Reads the linkable connections and opens the Link flow. */
  async function openUse() {
    setLoadingLinkable(true);
    setProblem(null);
    try {
      setPicking(await projectLinksClient.listLinkable(project.id));
    } catch (e) {
      setProblem(e instanceof ApiError && e.status === 403 && !e.detail ? 'Only a project admin can link a connection to this project.' : describeLinkFailure(e, 'read the connections you can link'));
    } finally {
      setLoadingLinkable(false);
    }
  }

  if (links.status !== 'ready') {
    return <HubLoadNotice loading={links.status === 'loading'} error={links.status === 'error' ? links.error : null} noun="the connections" onRetry={reload} />;
  }
  const rows = links.data;

  return (
    <section aria-label="Connections" className="flex flex-col gap-4" data-testid="project-connections-tab">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="section-title">Connections this project can use</h3>
        <Button variant="primary" size="sm" disabled={loadingLinkable} onClick={() => void openUse()}>
          + Use a connection
        </Button>
      </div>
      {notice && <Alert tone="success">{notice}</Alert>}
      {problem && <Alert tone="warning">{problem}</Alert>}

      {rows.length === 0 ? (
        <p className="text-sm text-ink-soft" data-testid="no-connections">
          This project cannot use any connection yet. Choose "Use a connection" to ask for one.
        </p>
      ) : (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Connections this project can use</caption>
            <thead>
              <tr>
                <th scope="col">Connection</th>
                <th scope="col">Type</th>
                <th scope="col">Signs in with</th>
                <th scope="col">Status</th>
                <th scope="col">Used by</th>
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => {
                const status = linkStatusWords(r.status);
                return (
                  <tr key={r.linkId} data-testid={`project-link-${r.connection.id}`}>
                    <td className="font-medium text-ink">{r.connection.name}</td>
                    <td className="text-ink-soft">{connectionTypeWords(r.connection.typeKey)}</td>
                    <td>
                      {loginWords(r.login)}
                      {mailPermissionWords(r.connection.typeKey, r.allowSend) && <span className="block text-xs text-ink-muted">{mailPermissionWords(r.connection.typeKey, r.allowSend)}</span>}
                    </td>
                    <td>
                      <StatusChip label={status.label} tone={status.tone} />
                    </td>
                    <td className="text-ink-soft">{usedByWords(r.usedBy)}</td>
                    <td>
                      <LinkRowActions
                        row={r}
                        connection={r.connection}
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

      <p className="text-sm text-ink-soft" data-testid="connections-footer">
        Connections are created once for the whole tenant (Configure &gt; Connections). Here you choose which ones this project uses and which of this project's logins each one signs in with.
      </p>

      {picking && (
        <LinkProjectDialog
          mode="create"
          project={project}
          chooseConnections={picking}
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
