/**
 * File: loginMessages.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The plain sentences of the Sign-in step: why Add a login is greyed out,
 * and what to do after each refusal of Add a login or Replace login (the server's stable codes). Nothing here can hold a secret:
 * a sentence names no user name, password, scope or vault path, and the server's own text is used only for the one code whose
 * title is the plain message (LOGIN_STORE_NOT_CONFIGURED).
 */
import { ApiError } from '@/shared/api/errors';

/** The sentence beside a greyed-out Add a login. */
export const STORE_NOT_CONFIGURED_MESSAGE = "This platform's vault does not take logins from the Console yet. Ask your platform team to store the login, then choose it here.";

/** The sentence for a 403 without a code: the permission is missing. */
export const NO_PERMISSION_MESSAGE = 'You need permission to manage connections and assets to add a login.';

/** The sentence for a 403 PUBLISH_REQUIRED on Replace login (SE-L01). */
export const PUBLISH_REQUIRED_MESSAGE = 'Only someone who can publish connections may replace a login that approved connections use.';

/**
 * The warning shown before the Replace login fields when approved connections use the login.
 * @param count Number of approved connections that use it.
 * @returns The plain warning.
 */
export function replaceWarning(count: number): string {
  return `This login is used by ${count} approved ${count === 1 ? 'connection' : 'connections'}. Replacing it changes the account they sign in with. You need permission to publish connections.`;
}

/**
 * The marker line shown when a login was replaced under approved connections.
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
 * Words why Add a login is not available.
 * @param reason The capabilities' reason code (or null).
 * @returns The plain sentence.
 */
export function describeCapabilityReason(reason: string | null | undefined): string {
  return reason === 'LOGIN_STORE_NOT_CONFIGURED' || !reason ? STORE_NOT_CONFIGURED_MESSAGE : 'Adding a login is not available on this platform right now. Choose a saved login, or ask your platform team.';
}

/**
 * Words a refused Add a login or Replace login.
 * @param e The error the client threw.
 * @returns One plain sentence with the fix. A 400's `field` says which input to fix.
 * @remarks Steps: a 403 without a code is the missing permission; each fixed code has its own sentence; LOGIN_INVALID names the field; anything else is a short generic line. No sentence repeats what was typed.
 */
export function describeLoginFailure(e: unknown): string {
  if (!(e instanceof ApiError)) return 'The login was not saved. Try again.';
  if (e.status === 403 && e.code === 'PUBLISH_REQUIRED') return PUBLISH_REQUIRED_MESSAGE;
  if (e.status === 403 && !e.code) return NO_PERMISSION_MESSAGE;
  switch (e.code) {
    case 'LOGIN_INVALID':
      if (e.field === 'username') return 'Enter the user name (1 to 256 characters).';
      if (e.field === 'password') return 'Enter the password (1 to 1,024 characters).';
      if (e.field === 'connectionName') return 'Give the connection a name in Details first.';
      if (e.field === 'loginName') return 'Give the login a name.';
      if (e.field === 'connectionId') return e.detail && e.detail.trim() !== '' ? e.detail : 'The connection for this login was not found. Close this window and try again.';
      return 'The login details are not valid. Check the name, user name and password.';
    case 'LOGIN_TYPE_NOT_SUPPORTED':
      return 'A login cannot be added here for this kind of connection. Ask your platform team to store it.';
    case 'LOGIN_NAME_TAKEN':
      return 'A login with this name already exists. Use another login name, or choose the saved login.';
    case 'LOGIN_SCOPE_EXHAUSTED':
      return 'Too many logins use a name like this connection. Rename the connection, or choose a saved login.';
    case 'LOGIN_SCOPE_CONFLICT':
      return 'Someone else added a login at the same moment. Select Save login again.';
    case 'LOGIN_RATE_LIMITED':
      return 'Too many logins were added just now. Wait a few minutes and try again.';
    case 'LOGIN_STORE_NOT_CONFIGURED':
      return e.message || STORE_NOT_CONFIGURED_MESSAGE;
    case 'LOGIN_STORE_UNAVAILABLE':
      return 'The vault could not take the login right now. Nothing was saved. Try again in a moment.';
    default:
      if (e.status === 404) return 'This login cannot be replaced here. Ask your platform team to store the new login.';
      return 'The login was not saved. Try again, or ask your platform team.';
  }
}
