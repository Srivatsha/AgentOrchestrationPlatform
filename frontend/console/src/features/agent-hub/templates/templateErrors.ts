/**
 * File: templateErrors.ts
 * Added 2026-11-19 (build-starter-agents). Plain-language wording for the engines a Planned template waits on and for
 * the ways "Use template" can be refused (409 Planned, 400 invalid choice, 404 gone, 403 no permission). Kept apart from the
 * components so the wording is tested once and no screen invents its own.
 * Updated 2026-11-25 (build-starter-agents phase 2): the stable error codes of the connection choices have their own plain wording.
 */
import { ApiError } from '@/shared/api/errors';

/**
 * Names an engine id in plain language.
 * @param engine The engine id the server lists (for example `browser` or `data-relational`).
 * @returns For example "browser engine" or "data relational engine".
 */
export function engineLabel(engine: string): string {
  return `${engine.replace(/[-_.]+/g, ' ').trim()} engine`;
}

/**
 * Words the reason a template cannot be used yet.
 * @param missing The engines that are not registered.
 * @returns A sentence naming them, or an empty string when none are missing.
 */
export function plannedReason(missing: readonly string[]): string {
  if (missing.length === 0) return '';
  return `Planned: this template needs the ${missing.map(engineLabel).join(' and the ')} before it can be used. It becomes available when that engine is registered.`;
}

/** Plain wording for the stable error codes the server sends when the chosen connections or Credential asset are refused. */
const CODE_MESSAGES: Record<string, string> = {
  CONNECTIONS_REQUIRED: 'This template needs at least one approved connection. Choose the connection or connections it should use.',
  TOO_MANY_CONNECTIONS: 'You chose more connections than this template allows. Remove some and try again.',
  DUPLICATE_CONNECTION: 'The same connection was chosen twice. Choose each connection once.',
  CONNECTIONS_NOT_ACCEPTED: 'This template does not use connections. Remove the connection choice.',
  CONNECTION_ENGINE_MISMATCH: 'One of the chosen connections is the wrong kind for this template (for example a database where a browser connection is needed).',
  CREDENTIAL_ASSET_NOT_SUPPORTED: 'This template does not take a Credential asset. Remove it.',
  CREDENTIAL_ASSET_INVALID: 'The Credential asset name is not valid. Choose one from the list.',
  SECURE_TEXT_ASSET_NOT_FOUND: 'That Credential asset was not found, or it is not a Credential asset. Choose one from the list.',
  SECURE_TEXT_SCOPE_MISMATCH: 'That Credential asset belongs to a different project. Choose a shared one or one in the same project.',
  TEMPLATE_TOOL_LIMIT: 'These choices would create more tools than one agent may have. Choose fewer connections.',
  CONNECTION_NOT_APPROVED: 'A chosen connection is not approved yet. Approve it (it needs an active revision and a published definition) and try again.',
  CONNECTION_ARCHIVED: 'A chosen connection is archived. Choose a connection that is not archived.',
  OPERATION_NOT_AVAILABLE: 'A chosen connection does not offer an operation this template needs. Check the published definition of the connection.',
};

/**
 * Words a refused "Use template".
 * @param error The caught value.
 * @returns A message that says what happened, and what is true afterwards only where the server guarantees it.
 * @remarks
 * Steps:
 * 0. A known error code (connection or Credential asset choices) gets its own plain sentence, plus "Nothing was created."; 404 with such a code is an unknown connection.
 * 1. 409 is a Planned template or a name clash: use the server's message. Either way no agent is left in the list (a refused copy is archived).
 * 2. 400 is an invalid alias, limit or name: show the server's detail.
 * 3. 404 is a template or project that is gone or not reachable; 403 is a missing agents.manage permission.
 * 4. Anything else is a generic failure.
 */
export function describeUseFailure(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not create the agent from this template. Check the agent list before you try again.';
  const known = error.code ? CODE_MESSAGES[error.code] : undefined;
  if (known) return `${known} Nothing was created.`;
  if (error.status === 404 && /connection/i.test(`${error.detail ?? ''} ${error.message}`)) return 'One of the chosen connections was not found, or you do not have access to it. Nothing was created.';
  if (error.status === 409) return `${error.message} No agent was added to your list.`;
  if (error.status === 400 || error.kind === 'validation') {
    const detail = error.detail ? ` ${error.detail}` : '';
    return `The server did not accept these choices.${detail} Nothing was created.`;
  }
  if (error.status === 404) return 'That template or project was not found, or you do not have access to it. Nothing was created.';
  if (error.status === 403 || error.kind === 'forbidden') return 'You do not have permission to create agents (agents.manage). Nothing was created.';
  return `Could not create the agent from this template: ${error.message}`;
}
