/**
 * File: definitionRefusal.ts
 * Added 2026-11-18 (build-connector-framework). Plain-language wording of the codes a definition-backed tool is refused
 * with: `definitionRefusalCode` on a tool version (why it cannot run now) and the same codes on a failed save or publish.
 * One sentence per code that says what is wrong and who can fix it; an unknown code gets a neutral sentence. The code
 * itself is never shown to the user.
 */

/**
 * Words a definition refusal code.
 * @param code The code from the server (for example DEFINITION_VERSION_NOT_PUBLISHED), or null.
 * @returns A sentence, or null when there is no code.
 */
export function definitionRefusalMessage(code: string | null | undefined): string | null {
  if (!code) return null;
  switch (code) {
    case 'DEFINITION_VERSION_NOT_PUBLISHED':
      return 'The connector definition version this tool uses is not published (it is a draft, deprecated or archived), so the tool cannot run. Pin a published version.';
    case 'CONNECTION_ARCHIVED':
      return 'The connection this tool uses was archived, so the tool cannot run. Choose another connection.';
    case 'CONNECTION_NOT_ACTIVE':
      return 'The connection this tool uses has no Active revision. A second person with publish rights must activate one before the tool can run.';
    case 'CONNECTION_CHANGED':
      return "The connection's credential scope changed after this tool was saved, so the tool is stopped. Save it again against the connection and have it published.";
    case 'DEFINITION_PIN_REQUIRED':
      return 'A tool that uses a connection needs a definition version, a connection and an operation together.';
    case 'DEFINITION_PIN_INVALID':
      return 'The connection or operation chosen does not belong to the pinned definition version. Choose the connection again.';
    case 'DEFINITION_INVALID':
      return 'The pinned definition version no longer passes validation, so the tool cannot run.';
    case 'DEFINITION_RUNTIME_UNAVAILABLE':
      return 'This platform cannot run definition-backed tools right now.';
    default:
      return 'This tool cannot run against its connector definition right now.';
  }
}

/**
 * Tells whether a code belongs to the definition path.
 * @param code Any ProblemDetails code.
 * @returns True for DEFINITION_* and CONNECTION_* codes.
 */
export function isDefinitionCode(code: string | null | undefined): boolean {
  return !!code && (code.startsWith('DEFINITION_') || code.startsWith('CONNECTION_'));
}
