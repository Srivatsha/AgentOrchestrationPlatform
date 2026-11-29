/**
 * File: linkWords.ts
 * Added 2026-11-26 (build-project-connections A8). The plain sentences of project connection links, in one place so the connection's
 * Projects tab, the project's Connections tab, the Link flow, the approval panel and the Approvals tab say the same thing: status
 * words and tones, the data-scope sentence, the kind line of the login picker, why "Add a new login" is greyed out, and how a refused
 * call is worded. Nothing here can hold a secret: a sentence names assets, connections and projects, never a user name, password,
 * scope name or vault path.
 */
import { ApiError } from '@/shared/api/errors';
import type { LinkLogin, LinkRevisionView, LinkDataScope } from '@/shared/api/IProjectLinksClient';
import type { StatusLineTone } from '@/shared/ui';

/** The row label for a link that serves workflows outside any project. */
export const OUTSIDE_PROJECT_LABEL = 'Workflows outside a project';

/** The line shown in place of step 2 when a connection has no operations to pick. */
export const NO_SEPARATE_DATA_LINE = 'This connection has no separate data to pick; the project can use all of it.';

/** The sentence beside a login the caller may not see by name. */
export const FALLBACK_REFUSAL = 'The request was not accepted. Try again, or ask a project admin.';

/**
 * Words a link's status.
 * @param status Approved, WaitingForApproval or ChangeWaitingForApproval.
 * @returns The label and the chip tone.
 */
export function linkStatusWords(status: string): { label: string; tone: StatusLineTone } {
  if (status === 'Approved') return { label: 'Approved', tone: 'success' };
  if (status === 'WaitingForApproval') return { label: 'Waiting for approval', tone: 'warning' };
  if (status === 'ChangeWaitingForApproval') return { label: 'Change waiting for approval', tone: 'info' };
  return { label: status, tone: 'neutral' };
}

/**
 * Words the type of a connection.
 * @param typeKey The connection type key.
 * @returns A short label such as "SQL Server".
 */
export function connectionTypeWords(typeKey: string): string {
  switch (typeKey) {
    case 'sql-server':
      return 'SQL Server';
    case 'rest-api':
      return 'REST API';
    case 'browser':
      return 'Browser';
    case 'mailbox':
      return 'Mailbox';
    default:
      return typeKey;
  }
}

/**
 * Words a login for a table cell.
 * @param login The login, or null for a connection without one.
 * @returns "Name (project asset)", "Name (shared asset)" or "No login".
 */
export function loginWords(login: LinkLogin | null): string {
  if (!login) return 'No login';
  if (login.scope === 'project') return `${login.name} (project asset)`;
  if (login.scope === 'shared') return `${login.name} (shared asset)`;
  return login.name;
}

/**
 * Words what a link lets the project read.
 * @param dataScope all or selected.
 * @param operationCount How many operations a selected link lists.
 * @returns A short phrase.
 */
export function dataScopeWords(dataScope: string, operationCount: number): string {
  if (dataScope === 'selected') return `Only ${operationCount} picked ${operationCount === 1 ? 'item' : 'items'}`;
  return 'Everything the connection offers';
}

/**
 * The line under the login picker.
 * @param offeredKindLabel The kind label the server offers ("SQL login"), or null.
 * @param typeKey The connection type key.
 * @returns "Only SQL login logins are offered, because this is a SQL Server connection. The asset points to the vault; nobody sees the password."
 */
export function kindLine(offeredKindLabel: string | null, typeKey: string): string {
  const lead = offeredKindLabel ? `Only ${offeredKindLabel} logins are offered, because this is a ${connectionTypeWords(typeKey)} connection.` : 'Only logins that fit this connection are offered.';
  return `${lead} The asset points to the vault; nobody sees the password.`;
}

/**
 * Words why "Add a new login" is not available.
 * @param reason The choices' reason code, or null.
 * @returns A plain sentence with the way forward.
 */
export function addLoginReasonWords(reason: string | null): string {
  switch (reason) {
    case 'LOGIN_TYPE_NOT_SUPPORTED':
      return 'A login cannot be created here for this kind of connection. Ask your platform team to create it, then choose it here.';
    default:
      return 'A login cannot be created here right now. Ask your platform team to create it, then choose it here.';
  }
}

/**
 * Words what changed in an approval, by change kind.
 * @param changeKind Create, ChangeLogin, ChangeData, ChangeLoginAndData or CarriedOver.
 * @returns A short phrase.
 */
export function changeKindWords(changeKind: string): string {
  switch (changeKind) {
    case 'Create':
      return 'New link';
    case 'ChangeLogin':
      return 'Change of login';
    case 'ChangeData':
      return 'Change of data';
    case 'ChangeLoginAndData':
      return 'Change of login and data';
    case 'CarriedOver':
      return 'Carried over';
    default:
      return changeKind;
  }
}

/**
 * Words a data scope in the approval panel.
 * @param scope The data scope.
 * @returns "Everything this connection offers (6)" or "Only these 4: Read invoices, ...".
 */
export function approvalScopeWords(scope: LinkDataScope): string {
  if (scope.mode === 'selected') {
    const names = scope.operations.map((o) => o.displayName).join(', ');
    return `Only ${scope.operations.length} of ${scope.totalOperations}: ${names}`;
  }
  return `Everything this connection offers (${scope.totalOperations})`;
}

/**
 * Words one "That login also reaches" line.
 * @param line The line.
 * @returns "Finance reporting database (approved for Month-end Close)" or the connection's own login.
 */
export function alsoReachesWords(line: LinkRevisionView['alsoReaches'][number]): string {
  if (line.via === 'connection') return `${line.connectionName} (this connection's own login)`;
  return `${line.connectionName} (${line.projectName ? `approved for ${line.projectName}` : 'approved for workflows outside a project'})`;
}

/**
 * Words a refused link call.
 * @param e The thrown value.
 * @param verb What was attempted, for the fallback ("link this project").
 * @returns The server's plain sentence when it sent one (every link refusal carries its own), else a short line by status.
 * @remarks Steps: a link refusal's `detail` is already plain words with the fix, so it is shown as it is; 429 and 403 and 404 without a detail get a fixed sentence; anything else a generic line that names the verb.
 */
export function describeLinkFailure(e: unknown, verb: string): string {
  if (!(e instanceof ApiError)) return `Could not ${verb}. Try again.`;
  if (e.detail && e.detail.trim() !== '') return e.detail;
  if (e.status === 429) return 'Too many link requests just now. Wait a few minutes and try again.';
  if (e.status === 403) return `You do not have permission to ${verb}.`;
  if (e.status === 404) return 'That item was not found. It may have been removed. Refresh and try again.';
  return `Could not ${verb}. ${e.message || FALLBACK_REFUSAL}`;
}

/**
 * Words what a mailbox link lets the project do (build-send-email-step).
 * @param typeKey The connection's type key.
 * @param allowSend Whether the link carries the Send email permission.
 * @returns "May read and send email" or "May read email" for a mailbox link; null for any other connection type.
 */
export function mailPermissionWords(typeKey: string | null | undefined, allowSend: boolean | undefined): string | null {
  if (typeKey !== 'mailbox') return null;
  return allowSend ? 'May read and send email' : 'May read email';
}
