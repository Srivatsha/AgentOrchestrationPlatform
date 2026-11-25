/**
 * File: CanvasTip.tsx
 * Added 2026-11-25 (build-canvas-connectors, pass C). The canvas tip as a small dismissible note floating at the canvas top-left
 * (it used to take a toolbar row). Dismissal is remembered per user in localStorage; a blocked or throwing storage only means the
 * tip returns next visit. Tokens only.
 */
import { useState } from 'react';
import { IconX } from '@/shared/ui/icons';

/** localStorage key of the dismissal, per user. */
export function canvasTipKey(userId: string | undefined): string {
  return `studio.canvas.tipDismissed.${userId ?? 'anonymous'}`;
}

/** Reads the dismissal; a storage error counts as "not dismissed". */
function readDismissed(key: string): boolean {
  try {
    return localStorage.getItem(key) === '1';
  } catch {
    return false;
  }
}

/**
 * Renders the tip until it is dismissed.
 * @param props `userId` scopes the remembered dismissal.
 * @returns The note, or null once dismissed.
 * @remarks
 * Steps:
 * 1. Start dismissed when storage says so for this user.
 * 2. The close button hides the note at once, then tries to remember it (errors ignored).
 */
export function CanvasTip({ userId }: { userId?: string }) {
  const key = canvasTipKey(userId);
  const [dismissed, setDismissed] = useState(() => readDismissed(key));
  if (dismissed) return null;
  return (
    <div role="note" data-testid="canvas-tip" className="absolute left-3 top-3 z-10 flex max-w-xs items-start gap-2 rounded-md border border-line bg-surface px-2.5 py-1.5 text-xs text-ink-muted shadow-sm">
      <span>
        Tip: hover any node and click its <span className="text-accent">+</span> to add and connect the next step in one click.
      </span>
      <button
        type="button"
        aria-label="Dismiss tip"
        title="Dismiss tip"
        className="flex-none rounded-sm text-ink-muted hover:text-ink focus-visible:outline focus-visible:outline-2 focus-visible:outline-accent"
        onClick={() => {
          setDismissed(true);
          try {
            localStorage.setItem(key, '1');
          } catch {
            // Best effort: without storage the tip simply returns next visit.
          }
        }}
      >
        <IconX size={12} />
      </button>
    </div>
  );
}
