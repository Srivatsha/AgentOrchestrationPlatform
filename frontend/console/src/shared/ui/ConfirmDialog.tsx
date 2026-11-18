/**
 * File: ConfirmDialog.tsx
 * Added 2026-11-07 (build-console-module-fixes, G13). A small confirmation step for destructive
 * actions (delete an asset, archive a project), required by the owner decision in component spec §23:
 * nothing destructive fires on a single click. Built on the shared `Dialog` shell so focus handling and
 * Escape-to-close are the same as every other dialog. Cancel is focused first (the safe default).
 * `tone="danger"` (build-console-design-system) styles the confirm button as the solid danger button;
 * every delete, archive, cancel-run, reject and rollback confirm passes it.
 */
import { useId, type ReactNode } from 'react';
import { Dialog } from './Dialog';

/**
 * Asks the user to confirm a destructive action.
 * @param title The dialog title, e.g. "Delete asset".
 * @param children The consequence, in plain words (what will be removed and what will not).
 * @param confirmLabel The confirm button text, e.g. "Delete".
 * @param busy True while the action is running; disables both buttons.
 * @param tone `default` (primary confirm button) or `danger` (solid danger confirm button, for destructive actions).
 * @param onConfirm Runs the action.
 * @param onCancel Closes without acting.
 */
export function ConfirmDialog({
  title,
  children,
  confirmLabel,
  busy = false,
  tone = 'default',
  onConfirm,
  onCancel,
}: {
  title: string;
  children: ReactNode;
  confirmLabel: string;
  busy?: boolean;
  tone?: 'default' | 'danger';
  onConfirm(): void;
  onCancel(): void;
}) {
  const bodyId = useId();
  return (
    <Dialog title={title} onClose={onCancel}>
      <div className="flex flex-col gap-4">
        <div id={bodyId} className="text-sm text-ink-soft">
          {children}
        </div>
        <div className="flex justify-end gap-2">
          <button type="button" className="btn-secondary" autoFocus disabled={busy} onClick={onCancel}>
            Cancel
          </button>
          <button type="button" className={tone === 'danger' ? 'btn-danger' : 'btn-primary'} disabled={busy} aria-describedby={bodyId} onClick={onConfirm}>
            {busy ? 'Working…' : confirmLabel}
          </button>
        </div>
      </div>
    </Dialog>
  );
}
