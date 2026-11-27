/**
 * File: loginMessages.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The plain sentences of the Sign-in step: why New login is greyed out,
 * and what to do after each refusal of New login (the server's stable codes).
 * Revision 3 (build-project-connections, owner 2026-11-26): the platform takes no username or password, so the replace and field sentences are gone;
 * the coded refusals show the server's own plain detail. Nothing here can hold a secret: a sentence names no user name, password, scope or
 * vault path.
 */
import { ApiError } from '@/shared/api/errors';

/** The sentence beside a greyed-out New login (the caller lacks the permission). */
export const STORE_NOT_CONFIGURED_MESSAGE = 'You need permission to manage connections and assets to create a login. Ask your platform team to create it, then choose it here.';

/** The sentence for a 403 without a code: the permission is missing. */
export const NO_PERMISSION_MESSAGE = 'You need permission to manage connections and assets to create a login.';

/**
 * The marker line shown when a login was replaced under approved connections (history written before replacing was retired).
 * @param at UTC time or null.
 * @param by Display name or null.
 * @returns The sentence, or null when nothing was replaced.
 */
export function loginReplacedText(at: string | null | undefined, by: string | null | undefined): string | null {
  if (!at) return null;
  const d = new Date(at);
  if (Number.isNaN(d.getTime())) return null;
  return `Login replaced ${d.toLocaleString()}${by ? ` by ${by}` : ''}`;
}

/**
 * Words why New login is not available.
 * @param reason The capabilities' reason code (or null).
 * @returns The plain sentence.
 */
export function describeCapabilityReason(reason: string | null | undefined): string {
  return !reason ? STORE_NOT_CONFIGURED_MESSAGE : 'Creating a login is not available right now. Choose a saved login, or ask your platform team.';
}

/**
 * Words a refused New login.
 * @param e The error the client threw.
 * @returns One plain sentence with the fix. The coded 400 and 403 refusals (values not accepted, kind not accepted, invalid, project admin required) show the server's own detail when it sent one.
 * @remarks Steps: a 403 without a code is the missing permission; the coded refusals that carry a plain server sentence use it; each other fixed code has its own sentence; anything else is a short generic line. No sentence repeats what was typed.
 */
export function describeLoginFailure(e: unknown): string {
  if (!(e instanceof ApiError)) return 'The login was not created. Try again.';
  const detail = e.detail && e.detail.trim() !== '' ? e.detail : null;
  if (e.status === 403 && !e.code) return NO_PERMISSION_MESSAGE;
  switch (e.code) {
    case 'LOGIN_VALUES_NOT_ACCEPTED':
      return detail ?? 'Logins are stored in your vault by your vault team; the platform never takes the values.';
    case 'LOGIN_KIND_NOT_ACCEPTED':
      return detail ?? 'This connection does not accept that kind of login.';
    case 'PROJECT_ADMIN_REQUIRED':
      return detail ?? 'Only a project admin can create a login for this project.';
    case 'LOGIN_INVALID':
      if (e.field === 'connectionName') return 'Give the connection a name in Details first.';
      if (e.field === 'loginName') return 'Give the login a name.';
      if (e.field === 'connectionId') return detail ?? 'The connection for this login was not found. Close this window and try again.';
      return detail ?? 'The login details are not valid. Check the name and the kind.';
    case 'LOGIN_TYPE_NOT_SUPPORTED':
      return 'A login cannot be created here for this kind of connection. Ask your platform team to store it.';
    case 'LOGIN_NAME_TAKEN':
      return detail ?? 'A login with this name already exists. Use another name, or choose the saved login.';
    case 'LOGIN_SCOPE_EXHAUSTED':
      return 'Too many logins use a name like this connection. Rename the connection, or choose a saved login.';
    case 'LOGIN_SCOPE_CONFLICT':
      return 'Someone else created a login at the same moment. Select Create login again.';
    case 'LOGIN_RATE_LIMITED':
      return 'Too many logins were added just now. Wait a few minutes and try again.';
    default:
      if (detail && e.status !== null && e.status >= 400 && e.status < 500) return detail;
      return 'The login was not created. Try again, or ask your platform team.';
  }
}
