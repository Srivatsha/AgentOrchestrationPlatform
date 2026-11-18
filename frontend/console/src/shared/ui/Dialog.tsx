/**
 * File: Dialog.tsx
 * A reusable modal shell, extracted from `ApprovalResolveDialog.tsx`'s own overlay/focus/Escape-
 * to-close pattern so every create/manage form in the new Tier 5 modules (Projects/Queues/Assets/
 * Personas) shares one consistent, accessible dialog chrome instead of four copies of it.
 *
 * Focus moves in on open, stays in while open, and returns on close. Beyond keyboard use this protects
 * work: with focus left behind on the page, a page-level shortcut such as Delete acts on whatever is
 * selected behind the modal.
 *
 * Updated 2026-11-08 (build-console-design-system review): close is the shared ghost icon button.
 * Updated 2026-11-15 (build-connector-operations-catalog): `placement="right"` makes it a side drawer (full height,
 * flush right), rendered in a portal and closing on Escape in the capture phase so a drawer opened inside another
 * dialog closes alone.
 */
import { useEffect, useId, useRef, type KeyboardEvent as ReactKeyboardEvent, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { IconX } from './icons';

/** Everything inside a dialog that Tab can land on. */
const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** Props of {@link Dialog}. */
export interface DialogProps {
  /** The heading, also the dialog's accessible name. */
  title: string;
  /** Called on Escape, on a click outside, and by the Close button. */
  onClose(): void;
  /** The body. */
  children: ReactNode;
  /** Tailwind max-width class of the panel. */
  widthClass?: string;
  /** `center` (default) or `right` for a side drawer. */
  placement?: 'center' | 'right';
}

/**
 * A modal dialog, centred by default or a right-hand drawer with `placement="right"`.
 * @param props See {@link DialogProps}.
 * @returns The overlay and panel; a drawer is portalled to the document body.
 * @remarks
 * Steps:
 * 1. On mount remember the focused element (the opener), focus the first control inside, and restore focus to the opener on unmount.
 * 2. Tab wraps at both ends of the panel.
 * 3. Escape closes (a drawer handles it in the capture phase and stops it so only the drawer closes).
 */
export function Dialog({ title, onClose, children, widthClass = 'max-w-md', placement = 'center' }: DialogProps) {
  const titleId = useId();
  const panelRef = useRef<HTMLDivElement>(null);
  const drawer = placement === 'right';

  useEffect(() => {
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const panel = panelRef.current;
    // A field the content already focused (autoFocus) stays focused; otherwise the first control
    // inside, skipping the header's Close so Enter can't dismiss the dialog by accident.
    if (panel && !panel.contains(document.activeElement)) {
      const controls = Array.from(panel.querySelectorAll<HTMLElement>(FOCUSABLE));
      (controls.find((c) => c.getAttribute('aria-label') !== 'Close') ?? controls[0] ?? panel).focus();
    }
    return () => opener?.focus();
  }, []);

  /** Keeps Tab inside the dialog by wrapping at both ends. */
  function trapTab(e: ReactKeyboardEvent<HTMLDivElement>) {
    if (e.key !== 'Tab' || !panelRef.current) return;
    const controls = Array.from(panelRef.current.querySelectorAll<HTMLElement>(FOCUSABLE));
    if (controls.length === 0) {
      e.preventDefault();
      return;
    }
    const first = controls[0];
    const last = controls[controls.length - 1];
    if (e.shiftKey && document.activeElement === first) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first.focus();
    }
  }

  useEffect(() => {
    /** Closes on Escape. */
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        onClose();
      }
    };
    /** A drawer listens in the capture phase and stops the event, so an outer dialog does not also close. */
    const onDrawerKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.stopPropagation();
        onClose();
      }
    };
    if (drawer) {
      document.addEventListener('keydown', onDrawerKeyDown, true);
      return () => document.removeEventListener('keydown', onDrawerKeyDown, true);
    }
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [onClose, drawer]);

  const overlayClass = drawer ? 'fixed inset-0 z-[60] flex justify-end bg-ink/40' : 'fixed inset-0 z-50 flex items-center justify-center bg-ink/40 p-4';
  const panelClass = drawer
    ? `h-full w-full ${widthClass} overflow-y-auto border-l border-line bg-surface-raised p-5 shadow-lg`
    : `max-h-[90vh] w-full ${widthClass} overflow-y-auto rounded-lg border border-line bg-surface-raised p-5 shadow-lg`;

  const node = (
    <div className={overlayClass} role="presentation" onClick={onClose}>
      <div ref={panelRef} role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1} onKeyDown={trapTab} className={panelClass} onClick={(e) => e.stopPropagation()}>
        <div className="mb-4 flex items-center justify-between">
          <h2 id={titleId} className="font-display text-lg font-semibold text-ink">
            {title}
          </h2>
          <button type="button" onClick={onClose} aria-label="Close" className="btn-ghost btn-icon btn-sm">
            <IconX size={16} />
          </button>
        </div>
        {children}
      </div>
    </div>
  );
  return drawer ? createPortal(node, document.body) : node;
}
