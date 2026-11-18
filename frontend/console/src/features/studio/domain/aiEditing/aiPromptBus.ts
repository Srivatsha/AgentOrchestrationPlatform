// File: aiPromptBus.ts
// A tiny publish/subscribe channel that lets any Studio surface (today: the ValidationPanel's
// "Fix with AI") hand a prefilled message to the AI chat panel without WorkflowStudioPage having
// to own and thread that state through two sibling components. Exactly one chat panel is mounted
// at a time; if none is subscribed, a request is held and delivered to the next subscriber so a
// click during panel mount is not lost.

type Listener = (prompt: string) => void;

let listener: Listener | null = null;
let held: string | null = null;
// Observers told that a prompt was requested (the Studio dock uses it to bring the Assistant tab forward). Several may exist; they never receive the text.
const activityObservers = new Set<() => void>();

/** Asks the chat panel to send `prompt` as the next user turn. */
export function requestAiPrompt(prompt: string): void {
  activityObservers.forEach((observe) => observe());
  if (listener) {
    listener(prompt);
  } else {
    held = prompt;
  }
}

/** Subscribes the chat panel; returns the unsubscribe function. Delivers a held request immediately. */
export function subscribeAiPrompts(next: Listener): () => void {
  listener = next;
  if (held !== null) {
    const pending = held;
    held = null;
    next(pending);
  }
  return () => {
    if (listener === next) listener = null;
  };
}

/** Observes prompt requests (without their text); returns the unsubscribe function. Added 2026-11-15 (build-console-nav-consolidation) so the right dock can reveal the Assistant. */
export function observeAiPromptRequests(observer: () => void): () => void {
  activityObservers.add(observer);
  return () => {
    activityObservers.delete(observer);
  };
}
