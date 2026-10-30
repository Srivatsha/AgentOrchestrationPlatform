/**
 * File: Dialog.tsx
 * A reusable modal shell, extracted from `ApprovalResolveDialog.tsx`'s own overlay/focus/Escape-
 * to-close pattern so every create/manage form in the new Tier 5 modules (Projects/Queues/Assets/
 * Personas) shares one consistent, accessible dialog chrome instead of four copies of it.
 */
import { useEffect, useId, type ReactNode } from 'react';
import { IconX } from './icons';

export function Dialog({ title, onClose, children }: { title: string; onClose(): void; children: ReactNode }) {
  const titleId = useId();

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        onClose();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-ink/40 p-4" role="presentation" onClick={onClose}>
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        className="w-full max-w-md rounded-lg border border-line bg-surface-raised p-5 shadow-lg"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="mb-4 flex items-center justify-between">
          <h2 id={titleId} className="font-display text-lg font-semibold text-ink">
            {title}
          </h2>
          <button type="button" onClick={onClose} aria-label="Close" className="rounded-sm p-1 text-ink-muted hover:bg-surface-2">
            <IconX size={16} />
          </button>
        </div>
        {children}
      </div>
    </div>
  );
}
