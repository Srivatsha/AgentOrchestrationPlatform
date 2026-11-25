/**
 * File: EarlySubmit.tsx
 * Added 2026-11-25 (build-destination-simplification); rewritten 2026-11-25 (build-setup-getting-started). A credential goes only to the
 * destination of a connection revision that was submitted for approval, so a Draft gets its login for Test and Discover only after a
 * submission. There is no separate button any more: "Run test" and the Discover buttons record the early submission first (see
 * `useBeforeRun` and the wizard's `ensureSubmitted`). This file holds the one short line that tells the user what that does. It holds
 * no secret: only the credential NAME is shown.
 */

/**
 * The one-line early-submit note.
 * @param props The credential scope name and the action word ("Testing" or "Discovering").
 * @returns One sentence saying the click submits the draft as "still setting up" and that Review is the real submit.
 */
export function EarlySubmitNote({ scope, action = 'Testing' }: { scope: string; action?: string }) {
  return (
    <p className="text-xs text-ink-muted" data-testid="early-submit-note">
      {`${action} with login ${scope} submits this draft as 'still setting up'; approvers can't approve it until you submit from Review.`}
    </p>
  );
}
