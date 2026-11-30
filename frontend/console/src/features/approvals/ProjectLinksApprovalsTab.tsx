/**
 * File: ProjectLinksApprovalsTab.tsx
 * Added 2026-11-26 (build-project-connections A8). The "Project links" view of the approval inbox (`?view=links`), shown only to people
 * who hold `connectors.publish`: the project link requests waiting for a second person (a new link, a change of login or data), newest
 * first, each with a Review button that opens the approval panel. A request the caller made themselves is marked "Your request" and
 * cannot be decided by them (the panel says so; the server refuses it too). The list reloads after a decision and when the page's
 * Refresh is used. A failed load is worded; no permission is guessed here beyond showing the tab.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { PendingLink } from '@/shared/api/IProjectLinksClient';
import { Alert, Button, EmptyState } from '@/shared/ui';
import { LinkApprovalDialog } from '@/features/agent-hub/connectors/links/LinkApprovalPanel';
import { OUTSIDE_PROJECT_LABEL, changeKindWords, describeLinkFailure, loginWords } from '@/features/agent-hub/connectors/links/linkWords';

/**
 * The pending project link requests.
 * @param props `refreshToken` changes when the page's Refresh is used; `onDecided` (optional) tells the page a decision was recorded so it can read the counts again; `projectId` (optional) keeps only the requests of that project (the page's Project filter).
 * @returns A table of the requests, an empty note, or a worded failure; plus the approval panel when one is opened.
 * @remarks
 * Steps:
 * 1. Load the pending list on mount and whenever the refresh token or a decision changes it.
 * 2. Show each request: project, connection, what changed, the login, who asked and when; mark the caller's own.
 * 3. Review opens the approval panel for that revision; after a decision the panel closes, a sentence says what happened and the list reloads.
 */
export function ProjectLinksApprovalsTab({ refreshToken, onDecided, projectId = null }: { refreshToken: number; onDecided?(): void; projectId?: string | null }) {
  const { projectLinksClient } = useClients();
  const [items, setItems] = useState<PendingLink[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [reviewing, setReviewing] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setError(null);
    projectLinksClient
      .listPending()
      .then((list) => {
        if (!cancelled) setItems(projectId ? list.filter((p) => p.project?.id === projectId) : list);
      })
      .catch((e: unknown) => {
        if (!cancelled) {
          setItems(null);
          setError(describeLinkFailure(e, 'load the project link requests'));
        }
      });
    return () => {
      cancelled = true;
    };
  }, [projectLinksClient, refreshToken, reload, projectId]);

  return (
    <section aria-label="Project links" className="flex flex-col gap-3" data-testid="links-tab">
      <p className="text-sm text-ink-soft">Requests to let a project use a connection, or to change the login or data it uses. A second person decides each one. Open one to see every other place its login already reaches.</p>
      {notice && <Alert tone="success">{notice}</Alert>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error}
        </p>
      )}
      {!error && items === null && <p className="text-sm text-ink-soft">Loading project link requests…</p>}
      {items && items.length === 0 && <EmptyState title="No project link requests are waiting." />}
      {items && items.length > 0 && (
        <div className="table-card">
          <table className="data-table">
            <caption className="sr-only">Project link requests waiting for approval</caption>
            <thead>
              <tr>
                <th scope="col">Project</th>
                <th scope="col">Connection</th>
                <th scope="col">Request</th>
                <th scope="col">Signs in with</th>
                <th scope="col">Requested by</th>
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((p) => (
                <tr key={p.revisionId} data-testid={`pending-link-${p.revisionId}`}>
                  <td className="font-medium text-ink">{p.project?.name ?? OUTSIDE_PROJECT_LABEL}</td>
                  <td>{p.connection.name}</td>
                  <td>{changeKindWords(p.changeKind)}</td>
                  <td>{loginWords(p.login)}</td>
                  <td>
                    {p.requestedBy.displayName}
                    <span className="block text-xs text-ink-muted">{new Date(p.requestedAt).toLocaleString()}</span>
                    {p.isOwnRequest && <span className="block text-xs font-medium text-ink-soft">Your request</span>}
                  </td>
                  <td className="text-right">
                    <Button size="sm" aria-label={`Review the request for ${p.project?.name ?? OUTSIDE_PROJECT_LABEL} and ${p.connection.name}`} onClick={() => setReviewing(p.revisionId)}>
                      Review
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {reviewing && (
        <LinkApprovalDialog
          revisionId={reviewing}
          onClose={() => setReviewing(null)}
          onDecided={(m) => {
            setReviewing(null);
            setNotice(m);
            setReload((n) => n + 1);
            onDecided?.();
          }}
        />
      )}
    </section>
  );
}
