/**
 * File: ReadOnlyNote.tsx
 * Added 2026-11-08 (build-console-permission-gating). The quiet note a page shows when the signed-in
 * user can look but not change anything there, so an empty action area reads as a deliberate
 * read-only view rather than a missing feature. Uses `role="note"` (not an alert: nothing is wrong)
 * and the muted surface tokens; the lock icon means the note is not colour-only.
 */
import type { ReactNode } from 'react';
import { IconLock } from '../icons';

/**
 * Renders a read-only note.
 * @param children The sentence, for example "You can view queues, but your personas do not allow creating them."
 */
export function ReadOnlyNote({ children }: { children: ReactNode }) {
  return (
    <p role="note" className="flex items-center gap-2 rounded-md border border-line bg-surface-2 px-3 py-2 text-sm text-ink-soft">
      <IconLock size={14} className="flex-none text-ink-muted" />
      <span>{children}</span>
    </p>
  );
}
