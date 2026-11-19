/**
 * File: templateErrors.ts
 * Added 2026-11-19 (build-starter-agents). Plain-language wording for the engines a Planned template waits on and for
 * the ways "Use template" can be refused (409 Planned, 400 invalid choice, 404 gone, 403 no permission). Kept apart from the
 * components so the wording is tested once and no screen invents its own.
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

/**
 * Words a refused "Use template".
 * @param error The caught value.
 * @returns A message that says what happened, and what is true afterwards only where the server guarantees it.
 * @remarks
 * Steps:
 * 1. 409 is a Planned template or a name clash: use the server's message. Either way no agent is left in the list (a refused copy is archived).
 * 2. 400 is an invalid alias, limit or name: show the server's detail.
 * 3. 404 is a template or project that is gone or not reachable; 403 is a missing agents.manage permission.
 * 4. Anything else is a generic failure.
 */
export function describeUseFailure(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not create the agent from this template. Check the agent list before you try again.';
  if (error.status === 409) return `${error.message} No agent was added to your list.`;
  if (error.status === 400 || error.kind === 'validation') {
    const detail = error.detail ? ` ${error.detail}` : '';
    return `The server did not accept these choices.${detail} Nothing was created.`;
  }
  if (error.status === 404) return 'That template or project was not found, or you do not have access to it. Nothing was created.';
  if (error.status === 403 || error.kind === 'forbidden') return 'You do not have permission to create agents (agents.manage). Nothing was created.';
  return `Could not create the agent from this template: ${error.message}`;
}
