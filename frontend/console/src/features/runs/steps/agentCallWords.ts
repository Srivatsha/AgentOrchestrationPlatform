/**
 * File: agentCallWords.ts
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The ONE small mapping from a delegated call's refusal or failure code to the short word on its status chip and the one short
 * sentence under "Why" in its details. Any code this file does not know gets the generic word for its state ("Blocked" for a refusal, "Failed" for a failure), so a new server
 * code never shows raw. No code, depth number or model text is ever returned: only these fixed words. This is the only place in the tree that lists codes.
 */

/** The word and the one-line reason for a code. */
export interface CallWord {
  /** The short chip word. */
  word: string;
  /** One short sentence for the details ("Why"). */
  why: string;
}

const NOT_ALLOWED: CallWord = { word: 'Not allowed', why: 'This agent may not be called from here.' };
const LIMIT: CallWord = { word: 'Limit reached', why: 'The step used up its allowance.' };

/** Known codes. Several codes can share one word. */
const WORDS: Readonly<Record<string, CallWord>> = {
  DELEGATE_NOT_READ_ONLY: NOT_ALLOWED,
  AGENT_KIND_NOT_AVAILABLE: NOT_ALLOWED,
  DELEGATE_UNVERIFIED: { word: 'Not verified', why: "This agent's version could not be verified." },
  DELEGATION_CYCLE: { word: 'Loop blocked', why: 'It would have called an agent already in this chain.' },
  DELEGATION_DEPTH: { word: 'Too deep', why: 'Agents may only call this far down.' },
  BUDGET_EXHAUSTED: LIMIT,
  ITERATION_LIMIT: LIMIT,
  CALLEE_ITERATION_LIMIT: { word: 'Limit reached', why: 'The called agent used all its allowed model turns.' },
  CALLEE_LOGIN_REFUSED: { word: 'Sign-in', why: 'The called agent could not sign in to its data source.' },
  AGENT_OUTPUT_MISMATCH: { word: 'Bad answer', why: 'The answer did not match its output contract.' },
  RESULT_INVALID: { word: 'Bad answer', why: 'The answer did not match its output contract.' },
  AGENT_REPORTED_FAILED: { word: 'Gave up', why: 'The called agent reported that it could not do the task.' },
  MODEL_CALL_FAILED: { word: 'Model error', why: 'The model call failed.' },
  TOOL_PLATFORM_FAULT: { word: 'Tool fault', why: 'A tool failed because of a platform fault.' },
  NO_RESULT: { word: 'No answer', why: 'The called agent finished without giving an answer.' },
  LLM_BUDGET_EXCEEDED: LIMIT,
  CONTEXT_LIMIT: LIMIT,
  AGENT_INPUT_MISMATCH: { word: 'Bad input', why: "The input did not match what the agent expects." },
  TIMED_OUT: { word: 'Timed out', why: 'The call took too long.' },
};

/** The generic words for a code that is not in the map (or has none), by what happened. */
const GENERIC: Readonly<{ refused: CallWord; failed: CallWord }> = {
  refused: { word: 'Blocked', why: 'The call was blocked.' },
  failed: { word: 'Failed', why: 'The call failed.' },
};

/**
 * Words a refusal or failure.
 * @param code The refusal code the server recorded, or null.
 * @param state The call's state (`refused` or `failed`; anything else counts as failed).
 * @returns The mapped word and reason for a known code, else the generic "Blocked" (refused) or "Failed" word.
 */
export function callWord(code: string | null | undefined, state: string): CallWord {
  const known = code ? WORDS[code] : undefined;
  if (known) return known;
  return state === 'refused' ? GENERIC.refused : GENERIC.failed;
}
