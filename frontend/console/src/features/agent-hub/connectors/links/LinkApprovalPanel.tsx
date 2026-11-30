/**
 * File: LinkApprovalPanel.tsx
 * Added 2026-11-26 (build-project-connections A8). The approval panel for one project link revision (a new link, a change of login or
 * data), opened from a connection's Projects tab and from Approvals > Project links. It shows what the approver is deciding in plain
 * rows: the project, the connection, where it goes, the login it signs in with and where that login comes from, every other place the
 * login already reaches, and what runs may do; a change also shows what it replaces. Then Comment (optional), Reject and Approve.
 * The requester cannot decide their own request: the buttons are off and the panel says "You cannot approve your own request.".
 * Rejecting asks for confirmation. A refusal (already decided, changed since, not allowed) shows the server's plain sentence.
 * Nothing here holds a user name, password or vault path: a login is its asset name, scope and kind.
 * Updated 2026-11-27 (build-project-connections-b, B4; SE-B19): each picked item shows its kind, description and, for a query, what it reads, so the approver knows what a granted key reads.
 * Updated 2026-11-27 (build-project-connections-b, link login read-only rule): a login status line and "Check this login" button (LinkLoginCheck), the blocked-approval sentence with Approve off, and a 409 WRITABLE_LOGIN_NOT_ALLOWED from Approve worded the same way.
 */
import { useCallback, useEffect, useState, type ReactNode } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { LinkRevisionView } from '@/shared/api/IProjectLinksClient';
import { Alert, Button } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { Dialog } from '@/shared/ui/Dialog';
import { LinkLoginCheckLine } from './LinkLoginCheck';
import { OUTSIDE_PROJECT_LABEL, alsoReachesWords, approvalScopeWords, changeKindWords, describeLinkFailure, loginWords } from './linkWords';

/** The sentence shown when the read-only rule stops Approve and the server sent none. */
const BLOCKED_WORDS = "This project's login can change data. Ask your DBA for a read-only login, then check the login again.";

/**
 * One labelled row of the summary.
 * @param props The label and the value.
 * @returns A definition row.
 */
function Row({ label, children, testId }: { label: string; children: ReactNode; testId?: string }) {
  return (
    <div className="grid grid-cols-1 gap-x-4 gap-y-0.5 sm:grid-cols-[11rem_1fr]" data-testid={testId}>
      <dt className="text-sm text-ink-soft">{label}</dt>
      <dd className="text-sm text-ink">{children}</dd>
    </div>
  );
}

/**
 * The picked items of a selected data scope, with what each is and reads.
 * @param props The data scope.
 * @returns Nothing for "everything"; for a selection, one line per item: name, kind label, description and the tables it reads (all text).
 */
function ScopeDetails({ scope }: { scope: LinkRevisionView['dataScope'] }) {
  if (scope.mode !== 'selected' || scope.operations.length === 0) return null;
  return (
    <ul className="mt-1 flex flex-col gap-1 text-xs text-ink-soft" data-testid="scope-details">
      {scope.operations.map((o) => (
        <li key={o.key} data-testid={`scope-item-${o.key}`}>
          <span className="font-medium text-ink">{o.displayName}</span>
          {o.kindLabel && <span className="ml-1">{`(${o.kindLabel})`}</span>}
          {o.description && <span className="block">{o.description}</span>}
          {o.readsFrom && o.readsFrom.length > 0 && <span className="block font-mono">{`Reads: ${o.readsFrom.join(', ')}`}</span>}
        </li>
      ))}
    </ul>
  );
}

/**
 * The approval panel, inside its dialog.
 * @param props The revision to show and the callbacks.
 * @returns A dialog with the summary and the decision controls.
 * @remarks
 * Steps:
 * 1. Load the approval view of the revision; a failed load is worded and nothing is offered.
 * 2. Show the summary rows; a change shows what it replaces; "That login also reaches" lists every other connection or link on the same login.
 * 3. Approve sends the comment and closes; Reject asks for confirmation first. Both are off when the view says the caller cannot approve.
 * 4. After a decision the caller is told in words and `onDecided` reloads the list behind the dialog.
 * 5. The login status line and Check button re-fetch the view when a check finishes; when the view says approval is blocked (the login can change data or was not checked) its sentence shows and Approve is off.
 */
export function LinkApprovalDialog({ revisionId, onClose, onDecided, pollMs }: { revisionId: string; onClose(): void; onDecided(message: string): void; pollMs?: number }) {
  const { projectLinksClient } = useClients();
  const [view, setView] = useState<LinkRevisionView | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [comment, setComment] = useState('');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [confirmReject, setConfirmReject] = useState(false);

  const [reloads, setReloads] = useState(0);
  const reload = useCallback(() => setReloads((n) => n + 1), []);

  useEffect(() => {
    let cancelled = false;
    projectLinksClient
      .getRevision(revisionId)
      .then((v) => {
        if (!cancelled) setView(v);
      })
      .catch((e: unknown) => {
        if (!cancelled) setLoadError(describeLinkFailure(e, 'open this request'));
      });
    return () => {
      cancelled = true;
    };
  }, [projectLinksClient, revisionId, reloads]);

  /**
   * Sends the decision.
   * @param kind approve or reject.
   * @remarks Steps: send the comment (or none); on success tell the caller what happened; on a refusal show the server's sentence and stay open.
   */
  async function decide(kind: 'approve' | 'reject') {
    if (!view) return;
    setBusy(true);
    setFailure(null);
    try {
      if (kind === 'approve') await projectLinksClient.approve(view.revisionId, comment.trim() || undefined);
      else await projectLinksClient.reject(view.revisionId, comment.trim() || undefined);
      onDecided(kind === 'approve' ? 'Approved. Runs can use it now.' : 'Rejected. Nothing changed for runs.');
    } catch (e) {
      if (kind === 'approve' && e instanceof ApiError && e.code === 'WRITABLE_LOGIN_NOT_ALLOWED') {
        setFailure(e.detail && e.detail.trim() !== '' ? e.detail : BLOCKED_WORDS);
        reload();
      } else setFailure(describeLinkFailure(e, kind === 'approve' ? 'approve this request' : 'reject this request'));
      setConfirmReject(false);
    } finally {
      setBusy(false);
    }
  }

  const projectName = view ? (view.project?.name ?? OUTSIDE_PROJECT_LABEL) : '';
  const when = view ? new Date(view.requestedAt).toLocaleString() : '';
  return (
    <Dialog title="Approve a project link" onClose={onClose} widthClass="max-w-2xl">
      <div className="flex flex-col gap-4" data-testid="link-approval">
        {loadError && <Alert tone="warning">{loadError}</Alert>}
        {!view && !loadError && <p className="text-sm text-ink-soft">Loading the request…</p>}
        {view && (
          <>
            <div>
              <h3 className="font-display text-base font-semibold text-ink">{`${changeKindWords(view.changeKind)}: ${projectName} uses ${view.connection.name}`}</h3>
              <p className="text-sm text-ink-soft">
                {`Requested by ${view.requestedBy.displayName} on ${when}.`}
                {!view.canApprove && <strong className="ml-1 text-ink" data-testid="cannot-approve">{view.cannotApproveReason ?? 'You cannot approve your own request.'}</strong>}
              </p>
            </div>
            <dl className="flex flex-col gap-2">
              <Row label="Project">{projectName}</Row>
              <Row label="Connection">{view.connection.name}</Row>
              {view.destination && <Row label="Goes to">{`${view.destination} (approved destination)`}</Row>}
              <Row label="Signs in with" testId="row-login">
                {view.login ? (
                  <>
                    {loginWords(view.login)} <span className="text-ink-soft">{`· ${view.login.kindLabel}`}</span>
                    {view.loginOrigin && (
                      <span className="block text-xs text-ink-soft" data-testid="login-origin">
                        {view.loginOrigin}
                      </span>
                    )}
                  </>
                ) : (
                  'No login (this connection does not use one)'
                )}
              </Row>
              {view.previousLogin && view.previousLogin.name !== view.login?.name && <Row label="Was signing in with">{loginWords(view.previousLogin)}</Row>}
              <Row label="That login also reaches" testId="also-reaches">
                {view.alsoReaches.length === 0 ? (
                  <span className="text-ink-soft">Nothing else.</span>
                ) : (
                  <ul className="flex flex-col gap-0.5">
                    {view.alsoReaches.map((a, i) => (
                      <li key={`${a.connectionName}-${a.projectName ?? ''}-${i}`}>{alsoReachesWords(a)}</li>
                    ))}
                  </ul>
                )}
              </Row>
              <Row label="What runs may do" testId="row-scope">
                {approvalScopeWords(view.dataScope)}
                <ScopeDetails scope={view.dataScope} />
              </Row>
              {view.connection.typeKey === 'mailbox' && (
                <Row label="May send email" testId="row-send">
                  {view.allowSend ? "Yes. Approving lets this project send email from the connection's Send as address, with this project's own login." : 'No'}
                  {view.previousAllowSend !== null && view.previousAllowSend !== undefined && view.previousAllowSend !== (view.allowSend === true) && <span className="block text-xs text-ink-muted">{`Was: ${view.previousAllowSend ? 'Yes' : 'No'}`}</span>}
                </Row>
              )}
              {view.previousDataScope && (
                <Row label="Was allowed">
                  {approvalScopeWords(view.previousDataScope)}
                  <ScopeDetails scope={view.previousDataScope} />
                </Row>
              )}
            </dl>

            <LinkLoginCheckLine revisionId={view.revisionId} check={view.loginCheck} pollMs={pollMs} onFinished={reload} />
            {view.approvalBlocked && (
              <Alert tone="danger">
                <span data-testid="approval-blocked">{view.approvalBlockedMessage ?? BLOCKED_WORDS}</span>
              </Alert>
            )}

            <div>
              <label className="field-label" htmlFor="link-approval-comment">
                Comment (optional)
              </label>
              <textarea id="link-approval-comment" className="field-input" rows={2} maxLength={1000} value={comment} onChange={(e) => setComment(e.target.value)} />
            </div>

            <div className="rounded-md bg-section-head p-3 text-sm text-ink-soft">
              <p className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Why a second person</p>
              <p className="mt-1">This decides which login reaches which system. You see every other place that login already goes.</p>
              <p className="mt-1">{`After approval, a run in ${projectName} that names ${view.connection.name} signs in${view.login ? ` as ${view.login.name}` : ''}. No other project can borrow it.`}</p>
            </div>

            {failure && (
              <p role="alert" className="text-sm text-danger" data-testid="decision-failure">
                {failure}
              </p>
            )}
            <div className="flex justify-end gap-2">
              <Button onClick={onClose}>Close</Button>
              <Button variant="danger-text" disabled={busy || !view.canApprove} onClick={() => setConfirmReject(true)}>
                Reject
              </Button>
              <Button variant="primary" disabled={busy || !view.canApprove || view.approvalBlocked === true} onClick={() => void decide('approve')}>
                Approve
              </Button>
            </div>
          </>
        )}
      </div>
      {confirmReject && view && (
        <ConfirmDialog title="Reject this request" confirmLabel="Reject" tone="danger" busy={busy} onCancel={() => setConfirmReject(false)} onConfirm={() => void decide('reject')}>
          {`${projectName} will not be able to use ${view.connection.name} through this request. ${view.changeKind === 'Create' ? 'The link is removed, so a new request can be made.' : 'The current login and data stay in force.'}`}
        </ConfirmDialog>
      )}
    </Dialog>
  );
}
