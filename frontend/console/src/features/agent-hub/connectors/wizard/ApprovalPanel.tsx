/**
 * File: ApprovalPanel.tsx
 * Added 2026-11-19 (build-connection-wizard). The approver's view of a connection submitted through the wizard: ONE
 * approval covers both the generated definition and the connection's revision. It shows what the approver is deciding on
 * (design 5.5): the generated definition as a diff (every operation with its method and whether it is added, removed or
 * changed, and the auth type before and after), the revision differences against the Active revision, the credential
 * line ("Credential <scope> will be sent to <host:port>: ..." with its allowed-list status as words), the contributors,
 * and the two hashes that Approve echoes back with the view's row version as If-Match. The maker (whoever prepared or
 * submitted it) is refused by the server (403 MAKER_CHECKER) unless the tenant does not require a second person, and the panel says
 * so in plain words. Approve is offered only to holders of `connectors.publish` and only for a Pending submission that has not changed since it was submitted.
 * Updated 2026-12-02 (build-simple-approvals): contributors are display only (they may approve); reason codes are MAKER and CAN_APPROVE_OWN; a self-approval-allowed
 * line sits beside Approve; an approved submission the caller decided on their own shows "Approved by you (a second person is not required in this tenant)";
 * a submitted project link shows as "Project link" and one Approve approves both.
 * Updated 2026-11-20 (polish part 2b): the withdraw button reads "Withdraw submission" and its confirmation and success notice say the draft stays.
 * Updated 2026-11-19 (revision 1): contributors are shown by display name (from `contributorNames`), with the short user id
 * beside a name that is "Unknown user" or shared by two people; an older server without names falls back to the short id.
 * Updated 2026-11-19 (part B): a SQL Server connection's details (server, port, database, encryption, read intent, cost limit) appear in
 * the settings table in plain words, and a notable change (the cost limit set to Off or Custom, the server certificate trusted
 * without checks) is highlighted with a word as well as a tint and explained above the table.
 * Updated 2026-11-25 (starter agents 2): Approve explains itself. The server sends `approval` (canApprove, reason, eligibleApprovers) computed for the caller; when Approve is disabled the panel shows that reason beside it
 * and "Who can approve: <names>" below, or only the reason when nobody can. Approve is shown to any caller of a Pending submission (a user without publish sees why it is unavailable).
 * Updated 2026-11-25 (SE-D03): a Parameters change that mentions `outboundHosts` says that setting has no effect (it is deprecated and ignored).
 * Updated 2026-11-27 (build-project-connections-b, B4): a relational submission shows "Data changes" (a plain list of added, changed and removed tables, views and queries with the SQL, inputs,
 * output columns, reads-from and whether it was test-run) instead of the method and path table; the whole definition stays collapsed below. When the server says approval is blocked
 * (the login can change data, or was never checked) the panel shows its sentence and Approve is disabled; there is no tick box. A 409 WRITABLE_LOGIN_NOT_ALLOWED and a 400 OPERATION_KEY_REUSED are worded.
 * Updated 2026-11-29 (build-send-email-step): a mailbox revision that turns sending on shows "Can send email as X through host:port", the sign-in sentence ("The sign-in comes from each linked project's own login, never from the workflow.") and the warning
 * "Approving lets any workflow in a linked project send from this address."; the SMTP settings appear in the before-and-after table in plain words.
 */
import { contributorLabels } from './wizardModel';
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { DataChangesList } from '../data/DataChangesList';
import type { OperationDiff, SubmissionView } from '@/shared/api/IConnectionWizardClient';
import { loginReplacedText } from './loginMessages';
import { useAuth } from '@/features/auth/AuthContext';
import { SELF_APPROVED_TEXT, isSelfApproved } from '@/shared/hooks/useApprovalRule';
import { Alert, Button, JsonView } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad } from '../../useHubLoad';
import { FailureAlert, FrameworkStatusChip, describeFrameworkFailure, formatWhen, type FrameworkFailure } from '../connectorDisplay';
import { useConnectorAccess } from '../useConnectorAccess';

/** The plain sentence for a maker-checker refusal of the one approval (the same words as the server's MAKER reason). */
export const MAKER_CHECKER_APPROVAL_MESSAGE = 'You prepared or submitted this connection, so someone else must approve it.';

/** Shown to the maker when the tenant does not require a second person, beside an enabled Approve. */
export const SELF_APPROVAL_ALLOWED_TEXT = 'A second person is not required in this tenant, so you can approve this yourself. It is recorded as self-approved.';

/** The sentence for an approval refused because the login can change data or was never checked (also the server's own text). */
export const WRITABLE_LOGIN_MESSAGE = "This connection's login can change data. Ask your DBA for a read-only login, then check the login again.";

/** The sentence for an approval refused because a name was reused for different content. */
export const KEY_REUSED_MESSAGE = 'A query or table in this submission uses a name that was used before for something different. The submitter must give it a new name and submit again.';

/** The mark and word for each kind of operation change, so a change is never colour alone. */
const CHANGE_LABEL: Record<string, string> = { added: '+ added', removed: '- removed', changed: '~ changed', unchanged: 'unchanged' };

/** Row tint of a change. */
const CHANGE_CLASS: Record<string, string> = { added: 'bg-success-tint', removed: 'bg-danger-tint', changed: 'bg-warning-tint', unchanged: '' };

/** Plain wording of a revision field name. */
const FIELD_LABEL: Record<string, string> = {
  baseUrl: 'Base URL',
  credentialScope: 'Credential scope',
  parameters: 'Parameters',
  maxRecordsPerCall: 'Records per call',
  server: 'Server',
  port: 'Port',
  database: 'Database',
  encryptMode: 'Encryption',
  trustServerCertificate: 'Trust the server certificate (Development only)',
  readIntent: 'Read from a read-only replica',
  costGuardMode: 'Query cost limit',
  costGuardLimit: 'Custom cost limit',
  canSendEmail: 'Can send email',
  smtpServer: 'SMTP server',
  smtpPort: 'SMTP port',
  smtpSecurity: 'SMTP security',
  sendAs: 'Send as',
  browserPer: 'Browser per',
  screenshotOnFailure: 'Screenshot when a step fails',
  screenshotPerStep: 'Screenshot after every step',
  trace: 'Record a trace',
  acceptDownloads: 'Accept downloads',
};

/** The Browser revision rows whose value the server sends as "yes" or "no". */
const YES_NO_FIELDS = new Set(['screenshotOnFailure', 'screenshotPerStep', 'trace', 'acceptDownloads']);

/** Words a stored value of a relational detail (the server sends booleans as True or False). */
function plainValue(field: string, value: string | null): string | null {
  if (value === null) return null;
  if (field === 'trustServerCertificate' || field === 'readIntent') return /^true$/i.test(value) ? 'Yes' : 'No';
  if (YES_NO_FIELDS.has(field)) return /^(yes|true)$/i.test(value) ? 'Yes' : 'No';
  if (field === 'costGuardMode') return value === 'Off' ? 'Off (no limit)' : value === 'Custom' ? 'Custom' : 'Default';
  if (field === 'canSendEmail') return /^yes$/i.test(value) ? 'Yes' : 'No';
  if (field === 'smtpSecurity') return value === 'startTls' ? 'STARTTLS' : value === 'implicitTls' ? 'TLS' : value === 'none' ? 'None (Development only)' : value;
  return value;
}

/** The sentences the approver reads when a revision switches sending on (build-send-email-step). */
export const SEND_SIGN_IN_TEXT = "The sign-in comes from each linked project's own login, never from the workflow.";
export const SEND_APPROVE_WARNING = 'Approving lets any workflow in a linked project send from this address.';

/**
 * Builds the approver's sending summary from the revision changes.
 * @param changes The revision's changed settings.
 * @returns "Can send email as X through host:port" when the revision turns sending on or changes it while it stays on; otherwise null.
 * @remarks Steps: read the After values of canSendEmail, sendAs, smtpServer and smtpPort; nothing when sending ends up off or the address and server are unknown.
 */
export function sendSummary(changes: readonly { field: string; before: string | null; after: string | null }[]): string | null {
  const after = (field: string) => changes.find((c) => c.field === field)?.after ?? null;
  const can = changes.find((c) => c.field === 'canSendEmail');
  if (!can || /^no$/i.test(can.after ?? '')) return null;
  const sendAs = after('sendAs');
  const server = after('smtpServer');
  if (!sendAs || !server) return null;
  const port = after('smtpPort');
  return `Can send email as ${sendAs} through ${server}${port ? `:${port}` : ''}`;
}

/**
 * Says when a changed setting carries a deprecated parameter the platform ignores.
 * @param c The changed field.
 * @returns A sentence for a Parameters change that mentions outboundHosts; otherwise null.
 */
export function deprecatedNote(c: { field: string; before: string | null; after: string | null }): string | null {
  if (c.field !== 'parameters') return null;
  return `${c.before ?? ''}${c.after ?? ''}`.includes('outboundHosts') ? 'outboundHosts has no effect: it is deprecated and ignored.' : null;
}

/**
 * Says whether a changed setting is one the approver should look at twice.
 * @param c The changed field.
 * @returns A sentence when the cost limit becomes Off or Custom, or the server certificate becomes trusted; otherwise null.
 */
function notableChange(c: { field: string; after: string | null }): string | null {
  if (c.field === 'costGuardMode' && c.after === 'Off') return 'The query cost limit is turned Off: the platform will no longer refuse very expensive queries on this connection.';
  if (c.field === 'costGuardMode' && c.after === 'Custom') return 'The query cost limit is set to a custom value instead of the platform default.';
  if (c.field === 'trustServerCertificate' && c.after !== null && /^true$/i.test(c.after)) return 'The server certificate is trusted without checks.';
  if (c.field === 'canSendEmail' && /^yes$/i.test(c.after ?? '')) return 'This connection will be able to send email.';
  if (c.field === 'smtpSecurity' && c.after === 'none') return 'Email is sent with no encryption (Development only).';
  return null;
}

/**
 * One operation row of the diff.
 * @param props The operation diff.
 * @returns A table row with the method, the path, and the change as a word and a mark.
 */
function OperationRow({ op }: { op: OperationDiff }) {
  return (
    <tr className={CHANGE_CLASS[op.change] ?? ''} data-change={op.change}>
      <td className="font-mono text-xs">{op.key}</td>
      <td className="font-mono text-xs">{op.method}</td>
      <td className="font-mono text-xs">{op.path}</td>
      <td className="text-xs">{CHANGE_LABEL[op.change] ?? op.change}</td>
    </tr>
  );
}

/**
 * The credential line with its status as words.
 * @param props The view.
 * @returns A tone-matched alert: info when the host is listed or no credential is used, warning otherwise.
 */
function CredentialLineView({ view }: { view: SubmissionView }) {
  const ok = view.credential.hostStatus === 'listed' || view.credential.hostStatus === 'noCredential';
  return (
    <div data-testid="credential-line" data-host-status={view.credential.hostStatus}>
      <Alert tone={ok ? 'info' : 'warning'} title={ok ? 'Credential' : view.credential.hostStatus === 'notListed' ? 'Credential is not approved for this server' : 'Credential (legacy host state)'}>
        {view.credential.text}
        {loginReplacedText(view.credential.loginReplacedAt, view.credential.loginReplacedByName) && (
          <p className="mt-1 text-sm font-medium" data-testid="login-replaced-approval">
            {loginReplacedText(view.credential.loginReplacedAt, view.credential.loginReplacedByName)}
          </p>
        )}
        {view.credential.loginOrigin && (
          <p className="mt-1 text-sm" data-testid="credential-login-origin">
            {view.credential.loginOrigin}
          </p>
        )}
        {view.credential.projectLinksText && (
          <p className="mt-1 text-sm font-medium" data-testid="credential-project-links">
            {view.credential.projectLinksText}
          </p>
        )}
        {view.credential.serverApproved === true && view.credential.scope && (
          <p className="mt-1 text-sm" data-testid="credential-server-approved">
            {`Server already approved for ${view.credential.scope}. This is for information: your approval is still required.`}
          </p>
        )}
      </Alert>
    </div>
  );
}

/**
 * The project link submitted together with the connection.
 * @param props The submission's link.
 * @returns A short block: the project, how it signs in, the data it may read, its status, and that one Approve approves both.
 */
function LinkBlock({ link, pending }: { link: NonNullable<SubmissionView['link']>; pending: boolean }) {
  const login = link.assetId === null && !link.scopeName ? 'No login needed' : (link.scopeName ?? 'A saved login');
  const data = link.dataScope === 'Selected' ? `Only ${link.operations.length} picked item${link.operations.length === 1 ? '' : 's'}${link.operations.length > 0 ? `: ${link.operations.join(', ')}` : ''}` : 'Everything this connection offers';
  return (
    <div className="rounded-md border border-line bg-section-head p-3 text-sm" data-testid="submission-link">
      <h4 className="text-sm font-semibold text-ink">Project link</h4>
      <dl className="mt-1 grid grid-cols-1 gap-x-4 gap-y-1 sm:grid-cols-[8rem_1fr]">
        <dt className="text-ink-soft">Project</dt>
        <dd className="text-ink">{link.projectName ?? 'A project you cannot see'}</dd>
        <dt className="text-ink-soft">Signs in with</dt>
        <dd className="text-ink">{login}</dd>
        <dt className="text-ink-soft">Data it can read</dt>
        <dd className="text-ink">{data}</dd>
        <dt className="text-ink-soft">Status</dt>
        <dd className="text-ink" data-testid="submission-link-status">{link.status === 'Pending' ? 'Waiting for approval' : link.status}</dd>
      </dl>
      {pending && link.status === 'Pending' && <p className="mt-2 text-xs text-ink-muted">Approving the connection also approves this link. Nothing else is linked.</p>}
    </div>
  );
}

/**
 * The approval panel of one connection.
 * @param props The connection id and an optional callback after an approval or withdrawal (the page reloads).
 * @returns Nothing when the connection never had a submission; else the review view with its actions.
 * @remarks
 * Steps:
 * 1. Read the newest submission as the review view.
 * 2. Show the definition diff, the revision diff, the credential line, the project link (when one was submitted), the people who worked on it and the hashes. An approved submission that the caller submitted and decided themselves says "Approved by you".
 * 3. Approve (enabled when the server says canApprove; otherwise disabled with the server's reason and the names of who can approve) asks to confirm and sends the view's row version and hashes; a 409 means what was shown is no longer what is stored, so it asks the approver to reload.
 * 4. Withdraw (manage permission, Pending) asks to confirm.
 */
export function ApprovalPanel({ connectionId, onChanged }: { connectionId: string; onChanged?(): void }) {
  const { connectionWizardClient } = useClients();
  const { session } = useAuth();
  const access = useConnectorAccess();
  const { state, reload } = useHubLoad(() => connectionWizardClient.getLatestSubmission(connectionId), [connectionWizardClient, connectionId]);
  const [pending, setPending] = useState<'approve' | 'withdraw' | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  if (state.status !== 'ready') return <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the approval" onRetry={reload} />;
  const view = state.data;
  if (!view) return null;
  const isPending = view.submission.status === 'Pending';
  const awaiting = isPending && view.awaitingDiscovery === true;
  const guidance = view.approval;
  const blocked = isPending && view.queryApprovalBlocked === true;
  const approvable = (guidance ? guidance.canApprove : view.readyForApproval !== false && !awaiting) && !blocked;
  const relationalView = view.definition.operations.some((o) => o.kind !== undefined && o.kind !== null);

  /** Runs the approve or withdraw call. */
  async function run(kind: 'approve' | 'withdraw') {
    if (!view) return;
    setPending(null);
    setBusy(true);
    setFailure(null);
    try {
      if (kind === 'approve') {
        await connectionWizardClient.approve(view.submission.submissionId, { rowVersion: view.revisionRowVersion, manifestSha256: view.manifestSha256, revisionSha256: view.revisionSha256 });
        setNotice(view.link && view.link.status === 'Pending' ? 'Approved. The connection is active, its definition is published and its project link is approved.' : 'Approved. The connection is active and its definition is published.');
      } else {
        await connectionWizardClient.withdraw(view.submission.submissionId);
        setNotice('The submission was withdrawn. The connection is a draft again and can be submitted again.');
      }
      reload();
      onChanged?.();
    } catch (e) {
      if (e instanceof ApiError && e.code === 'WRITABLE_LOGIN_NOT_ALLOWED') {
        setFailure({ kind: 'conflict', message: WRITABLE_LOGIN_MESSAGE, reload: true, problems: [] });
      } else if (e instanceof ApiError && (e.code === 'OPERATION_KEY_REUSED' || e.errors.some((x) => x.code === 'OPERATION_KEY_REUSED'))) {
        setFailure({ kind: 'validation', message: KEY_REUSED_MESSAGE, reload: false, problems: [] });
      } else setFailure(describeFrameworkFailure(e, kind === 'approve' ? 'approve this connection' : 'withdraw this submission', MAKER_CHECKER_APPROVAL_MESSAGE));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-label="Approval" className="flex flex-col gap-3 rounded-md border border-line bg-surface p-4" data-testid="approval-panel">
      <header className="flex flex-wrap items-center gap-2">
        <h3 className="font-display text-lg font-semibold text-ink">Approval</h3>
        <FrameworkStatusChip status={view.submission.status === 'Pending' ? 'Draft' : view.submission.status === 'Approved' ? 'Active' : view.submission.status} />
        {awaiting && <span data-testid="awaiting-discovery-chip" className="rounded-sm bg-warning-tint px-2 py-0.5 text-xs font-semibold text-ink">Waiting for Discover</span>}
        <span className="text-xs text-ink-muted">{`Submission ${view.submission.status}, submitted ${formatWhen(view.submission.submittedAt)}`}</span>
      </header>
      {notice && <Alert tone="success">{notice}</Alert>}
      {view.submission.status === 'Approved' && isSelfApproved(view.submission.submittedBy, view.submission.decidedBy) && session?.userId === view.submission.decidedBy && (
        <p className="text-sm font-medium text-ink" data-testid="approved-by-you">{SELF_APPROVED_TEXT}</p>
      )}
      {failure && <FailureAlert failure={failure} onReload={reload} />}
      {awaiting && (
        <Alert tone="warning" title="Waiting for Discover">
          This was submitted early so its login could be tested. It cannot be approved until the submitter chooses tables and views in Discover and submits again.
        </Alert>
      )}
      {view.changedSinceSubmitted && isPending && (
        <Alert tone="warning" title="Changed since it was submitted">
          The draft was edited after it was submitted. The submitter must submit it again before it can be approved.
        </Alert>
      )}

      {blocked && (
        <div data-testid="query-approval-blocked">
          <Alert tone="warning" title="Approval is not possible yet">
            {view.queryApprovalBlockedMessage ?? WRITABLE_LOGIN_MESSAGE}
          </Alert>
        </div>
      )}
      {relationalView && <DataChangesList operations={view.definition.operations} />}

      <div className="flex flex-col gap-1" data-testid="definition-diff">
        <h4 className="text-sm font-semibold text-ink">
          {view.definition.kind === 'new' ? 'Generated definition (new)' : view.definition.kind === 'none' ? 'Generated definition (not changed)' : 'Generated definition (changes)'}
        </h4>
        <p className="text-xs text-ink-muted">{`Sign-in type: ${view.definition.authBefore ? `${view.definition.authBefore} to ` : ''}${view.definition.authAfter ?? 'none'}`}</p>
        {!relationalView && (
        <div className="overflow-x-auto rounded-md border border-line">
          <table className="data-table">
            <caption className="sr-only">Operations of the generated definition</caption>
            <thead>
              <tr>
                <th scope="col">Key</th>
                <th scope="col">Method</th>
                <th scope="col">Path</th>
                <th scope="col">Change</th>
              </tr>
            </thead>
            <tbody>
              {view.definition.operations.map((o) => (
                <OperationRow key={o.key} op={o} />
              ))}
            </tbody>
          </table>
        </div>
        )}
        <details>
          <summary className="cursor-pointer text-xs text-ink-soft">Show the whole generated definition</summary>
          <JsonView value={view.definition.manifestJson} label="Generated definition" testId="approval-manifest" maxHeightClass="max-h-64" />
        </details>
      </div>

      <div className="flex flex-col gap-1" data-testid="revision-diff">
        <h4 className="text-sm font-semibold text-ink">Connection settings</h4>
        {view.revision.some((c) => notableChange(c) !== null) && (
          <div data-testid="notable-changes">
            <Alert tone="warning" title="Notable change to check before approving">
              <ul className="list-disc pl-5">
                {view.revision.flatMap((c) => {
                  const text = notableChange(c);
                  return text ? [<li key={c.field}>{text}</li>] : [];
                })}
              </ul>
            </Alert>
          </div>
        )}
        {sendSummary(view.revision) && (
          <div data-testid="send-summary">
            <Alert tone="warning" title="Sending email">
              <p className="font-medium">{sendSummary(view.revision)}</p>
              <p className="mt-1 text-sm">{SEND_SIGN_IN_TEXT}</p>
              <p className="mt-1 text-sm font-medium">{SEND_APPROVE_WARNING}</p>
            </Alert>
          </div>
        )}
        {view.revision.length === 0 ? (
          <p className="text-sm text-ink-soft">No setting differs from the Active revision.</p>
        ) : (
          <details data-testid="settings-before-after">
            <summary className="cursor-pointer text-xs text-ink-soft">{`Settings before and after (${view.revision.length})`}</summary>
          <table className="data-table">
            <caption className="sr-only">Connection settings that changed</caption>
            <thead>
              <tr>
                <th scope="col">Setting</th>
                <th scope="col">Now</th>
                <th scope="col">After approval</th>
              </tr>
            </thead>
            <tbody>
              {view.revision.map((c) => (
                <tr key={c.field} className={notableChange(c) ? 'bg-warning-tint' : ''} data-notable={notableChange(c) ? 'true' : undefined}>
                  <td>
                    {FIELD_LABEL[c.field] ?? c.field}
                    {notableChange(c) && <span className="ml-1 text-xs font-semibold text-ink">(notable)</span>}
                    {deprecatedNote(c) && <p className="mt-1 text-xs text-ink-muted">{deprecatedNote(c)}</p>}
                  </td>
                  <td className="break-all font-mono text-xs">{plainValue(c.field, c.before) ?? <span className="font-sans text-ink-muted">None</span>}</td>
                  <td className="break-all font-mono text-xs">{plainValue(c.field, c.after) ?? <span className="font-sans text-ink-muted">None</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
          </details>
        )}
      </div>

      <CredentialLineView view={view} />

      {view.link && <LinkBlock link={view.link} pending={isPending} />}

      <div data-testid="contributors" className="text-sm">
        <h4 className="text-sm font-semibold text-ink">Who worked on this</h4>
        <p className="text-xs text-ink-muted">Everyone who saved any part of it, and the person who submitted it. This is for information.</p>
        <ul className="mt-1 flex flex-wrap gap-2">
          {contributorLabels(view).map((p) => (
            <li key={p.userId} className="rounded-sm bg-surface-2 px-2 py-0.5 text-xs text-ink-soft">
              <span className="font-medium text-ink">{p.name}</span>
              {p.showId && <span className="ml-1 font-mono text-ink-muted">{p.shortId}</span>}
              {p.submitted ? ' (submitted)' : ''}
            </li>
          ))}
        </ul>
      </div>

      <p className="break-all font-mono text-xs text-ink-muted" data-testid="approval-hashes">{`Definition ${view.manifestSha256.slice(0, 16)}...  Settings ${view.revisionSha256.slice(0, 16)}...`}</p>

      {isPending && (
        <div className="flex flex-wrap items-center gap-2">
          {(access.canPublish || guidance) && (
            <Button variant="primary" disabled={busy || view.changedSinceSubmitted || !approvable} onClick={() => setPending('approve')}>
              Approve
            </Button>
          )}
          {access.canManage && (
            <Button variant="danger-text" disabled={busy} onClick={() => setPending('withdraw')}>
              Withdraw submission
            </Button>
          )}
          {!guidance && !access.canPublish && <span className="text-xs text-ink-muted">Approving needs permission to publish connectors.</span>}
          {!guidance && access.canPublish && !approvable && <span className="text-xs text-ink-muted" data-testid="approve-blocked">Approve is available once the tables are chosen and the revision is submitted again.</span>}
          {guidance && !guidance.canApprove && <span className="text-sm text-ink-soft" data-testid="approve-reason">{guidance.reason}</span>}
          {guidance && guidance.canApprove && (guidance.selfApproval === true || guidance.reasonCode === 'CAN_APPROVE_OWN') && <span className="text-sm text-ink-soft" data-testid="self-approval-allowed">{SELF_APPROVAL_ALLOWED_TEXT}</span>}
        </div>
      )}
      {isPending && guidance && !guidance.canApprove && !guidance.noEligibleApprover && guidance.eligibleApprovers.length > 0 && (
        <p className="text-xs text-ink-muted" data-testid="eligible-approvers">{`Who can approve: ${guidance.eligibleApprovers.join(', ')}`}</p>
      )}

      {pending && (
        <ConfirmDialog
          title={pending === 'approve' ? 'Approve this connection' : 'Withdraw this submission'}
          confirmLabel={pending === 'approve' ? 'Approve' : 'Withdraw submission'}
          tone={pending === 'approve' ? 'default' : 'danger'}
          busy={busy}
          onCancel={() => setPending(null)}
          onConfirm={() => void run(pending)}
        >
          {pending === 'approve'
            ? `This publishes the generated definition and makes this connection active in one step${view.link && view.link.status === 'Pending' ? ', and approves its project link' : ''}. Tools can use it afterwards. You are approving exactly what is shown here.`
            : 'Withdraw this submission? The draft stays and you can submit it again.'}
        </ConfirmDialog>
      )}
    </section>
  );
}
