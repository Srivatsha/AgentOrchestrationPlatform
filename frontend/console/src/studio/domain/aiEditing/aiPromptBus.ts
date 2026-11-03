// File: aiPromptBus.ts
// A tiny publish/subscribe channel that lets any Studio surface (today: the ValidationPanel's
// "Fix with AI") hand a prefilled message to the AI chat panel without WorkflowStudioPage having
// to own and thread that state through two sibling components. Exactly one chat panel is mounted
// at a time; if none is subscribed, a request is held and delivered to the next subscriber so a
// click during panel mount is not lost.

type Listener = (prompt: string) => void;

let listener: Listener | null = null;
let held: string | null = null;

/** Asks the chat panel to send `prompt` as the next user turn. */
export function requestAiPrompt(prompt: string): void {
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
