/**
 * File: publishErrors.ts
 * Added 2026-11-13 (build-library-console). Turns a failed catalog write (publish, save, archive) into the message
 * and the follow-up the Agent Hub shows. The one that matters is the publish: the server refuses with 428 when the
 * row-version token is missing, 400 when it is malformed, and 409 for two different reasons that need different
 * advice, "the version changed since you looked" (reload) and the maker-checker rule (a different person must
 * publish). They share a status, so the 409's own message decides which. No message here contains request content.
 */
import { ApiError } from '@/shared/api/errors';
import { definitionRefusalMessage, isDefinitionCode } from './connectors/definitionRefusal';

/** What kind of failure it was, which decides the follow-up. */
export type CatalogFailureKind = 'stale' | 'maker-checker' | 'precondition' | 'forbidden' | 'not-found' | 'conflict' | 'validation' | 'network' | 'unknown';

/** A failed write, classified and worded for the page. */
export interface CatalogFailure {
  readonly kind: CatalogFailureKind;
  /** The sentence shown in the alert. */
  readonly message: string;
  /** True when reloading the item from the server is the right next step. */
  readonly reload: boolean;
  /** When several things failed together (a rename and a draft save), each one's sentence; the page lists them. */
  readonly details?: readonly string[];
  /** The tools a TOOLS_NOT_PUBLISHED / TOOLS_NOT_IN_DRAFT refusal names; the page shows each as a link to the tool. */
  readonly tools?: readonly { toolId: string; name: string }[];
}

/**
 * Classifies and words a failed write.
 * @param error Whatever the client rejected with.
 * @param action A short verb phrase for the generic messages, for example `publish this version`.
 * @returns The classified failure.
 * @remarks
 * Steps:
 * 0. TOOLS_NOT_PUBLISHED and TOOLS_NOT_IN_DRAFT (a template's tools would be left out of the agent) show the server's message and carry the tools for links.
 * 1. A non-ApiError is an unknown failure. The server codes OPERATION_NOT_AVAILABLE (a tool names a Planned operation of a partly available connector) and CONNECTOR_NOT_AVAILABLE (the connector has no Available operation at all) each get their own plain sentence, whatever the status.
 * 2. 428 means the publish carried no version token (reload and try again).
 * 3. 409: a message naming a different person is the maker-checker refusal (shown as the server worded it; reloading will not help); one mentioning reload or a change is a stale version (reload); any other is a plain conflict, shown as worded.
 * 4. 400 shows what the server said was invalid; 403, 404 and network failures get their own plain sentence.
 */
export function describeCatalogFailure(error: unknown, action: string): CatalogFailure {
  if (!(error instanceof ApiError)) return { kind: 'unknown', message: `Could not ${action}.`, reload: false };
  if (error.code === 'TOOLS_NOT_PUBLISHED' || error.code === 'TOOLS_NOT_IN_DRAFT') {
    // The server's own message says what to do (publish the tools, or add them to the draft); the page links each tool.
    return { kind: 'conflict', message: error.message, reload: false, tools: error.tools };
  }
  if (error.code === 'OPERATION_NOT_AVAILABLE') {
    return {
      kind: 'validation',
      message: `The connector operation this tool names is Planned: it is described only and the platform cannot run it yet, so nothing was done. Choose an Available operation, then try to ${action} again.`,
      reload: false,
    };
  }
  if (error.code === 'CONNECTOR_NOT_AVAILABLE') {
    return {
      kind: 'validation',
      message: `The connector this tool uses has no Available operation yet: it is described only and the platform cannot run it, so nothing was done. Choose a connector that has an Available operation, then try to ${action} again.`,
      reload: false,
    };
  }
  if (error.code === 'SCOPE_NAME_INVALID') {
    return { kind: 'validation', message: `The credential scope name was not accepted, so nothing was saved. A scope name may use ASCII letters, digits and inner hyphens only, 1 to 40 characters. It only names the credential: the secret lives in the vault. Correct the name, then try to ${action} again.`, reload: false };
  }
  if (error.code === 'FIXED_PARAMETERS_INVALID') {
    const why = error.detail ?? error.message;
    return { kind: 'validation', message: `A fixed parameter was not accepted, so nothing was saved. ${why} Change or remove it, then try to ${action} again.`, reload: false };
  }
  if (error.kind === 'validation' && /fixedParameters must not contain secrets/i.test(`${error.detail ?? ''} ${error.message}`)) {
    return { kind: 'validation', message: `A fixed parameter value looks like a secret, so nothing was saved. Fixed values are stored in plain text and are visible to everyone who can read the tool. Remove it and name a credential scope on the connection instead, then try to ${action} again.`, reload: false };
  }
  if (isDefinitionCode(error.code)) {
    return { kind: 'validation', message: `${definitionRefusalMessage(error.code)} Nothing was done.`, reload: false };
  }
  if (error.status === 428) {
    return { kind: 'precondition', message: 'The page did not send the version it was showing, so nothing was changed. Reload and try again.', reload: true };
  }
  if (error.status === 409) {
    if (/different person|another person|independent/i.test(error.message)) return { kind: 'maker-checker', message: error.message, reload: false };
    if (/reload|changed|reviewed/i.test(error.message)) {
      return {
        kind: 'stale',
        message: 'This version changed since you looked at it, so nothing was published. Reload to see the current content, review it, then publish again.',
        reload: true,
      };
    }
    return { kind: 'conflict', message: error.message, reload: false };
  }
  if (error.kind === 'validation') {
    const detail = error.detail ? ` ${error.detail}` : '';
    return { kind: 'validation', message: `The server did not accept this.${detail}`, reload: false };
  }
  if (error.kind === 'forbidden') return { kind: 'forbidden', message: `You do not have permission to ${action}.`, reload: false };
  if (error.kind === 'not-found') return { kind: 'not-found', message: 'That item was not found. It may have been removed or you may not have access to it.', reload: false };
  if (error.kind === 'network') return { kind: 'network', message: error.message, reload: false };
  return { kind: 'unknown', message: `Could not ${action}: ${error.message}`, reload: false };
}

/**
 * Words one non-blocking warning returned with a successful agent publish.
 * @param warning The warning from the server (code and message).
 * @returns Plain-language text; the server's own message for a code this screen does not know.
 */
export function publishWarningText(warning: { code: string; message: string }): string {
  if (warning.code === 'READ_AND_WRITE_TOOLS_COMBINED') {
    return 'This agent can read connector data and also change data with another tool. Check that its instructions cannot be used to copy data out.';
  }
  return warning.message;
}
