// File: testRunInput.ts
// Helpers for the Test run dialog's JSON input: validating the text before it is sent, and
// remembering the last input per workflow for the browser session (sessionStorage, so it survives a
// page refresh but not a new session, and never leaves the browser).

/** Result of checking the input text. */
export type RunInputCheck = { readonly ok: true; readonly json: string } | { readonly ok: false; readonly message: string };

/** What the input box holds when a workflow has no remembered input. */
export const DEFAULT_RUN_INPUT = '{}';

/**
 * The sessionStorage key for one workflow's last input.
 * @param workflowId The workflow.
 * @returns The storage key.
 */
function storageKey(workflowId: string): string {
  return `studio.testRunInput.${workflowId}`;
}

/**
 * Checks the typed input before it is sent.
 * @param text What the user typed.
 * @returns ok with the JSON to send, or the reason it is not valid JSON.
 * @remarks
 * Steps:
 * 1. Blank text means "no input" and is sent as an empty object.
 * 2. Otherwise it must parse as JSON; the parser's own message is shown so the user can find the typo.
 * 3. The original text (trimmed) is sent, not a re-serialization, so what the run shows is what was typed.
 */
export function checkRunInput(text: string): RunInputCheck {
  const trimmed = text.trim();
  if (trimmed === '') return { ok: true, json: DEFAULT_RUN_INPUT };
  try {
    JSON.parse(trimmed);
    return { ok: true, json: trimmed };
  } catch (err) {
    return { ok: false, message: `Not valid JSON: ${err instanceof Error ? err.message : 'parse error'}` };
  }
}

/**
 * Reads the input last used for a workflow in this session.
 * @param workflowId The workflow.
 * @returns The remembered text, or {@link DEFAULT_RUN_INPUT} when none (or storage is unavailable).
 */
export function getLastRunInput(workflowId: string): string {
  try {
    return window.sessionStorage.getItem(storageKey(workflowId)) ?? DEFAULT_RUN_INPUT;
  } catch {
    return DEFAULT_RUN_INPUT;
  }
}

/**
 * Remembers the input just used for a workflow. Storage failures are ignored: remembering is a
 * convenience, never a reason to block a run.
 * @param workflowId The workflow.
 * @param text The input text that was sent.
 */
export function setLastRunInput(workflowId: string, text: string): void {
  try {
    window.sessionStorage.setItem(storageKey(workflowId), text);
  } catch {
    /* ignore */
  }
}
