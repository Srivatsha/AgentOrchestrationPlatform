/**
 * File: useFocusEscape.ts
 * Added 2026-11-25 (build-canvas-connectors, pass C). Esc leaves Studio's focus mode. The listener exists only while focus mode is on
 * (so it is active only on the Studio page, which turns focus off when it unmounts), and it steps aside for anything that uses Esc
 * for itself: an event something already handled, or one whose target is inside an open dialog, menu, listbox, input, textarea,
 * select or contenteditable element.
 */
import { useEffect } from 'react';

/** Elements whose own Esc handling must win over leaving focus mode. */
const OWNS_ESCAPE = '[role="dialog"], [role="alertdialog"], [role="menu"], [role="listbox"], [role="combobox"], input, textarea, select, [contenteditable=""], [contenteditable="true"]';

/**
 * Tells whether an Esc key event should leave focus mode.
 * @param e The keydown event.
 * @returns `true` when it is a plain Esc nobody else has claimed.
 * @remarks
 * Steps:
 * 1. Only the Escape key counts.
 * 2. An event already handled (`defaultPrevented`) is left alone.
 * 3. An event from inside a dialog, menu, listbox, field or editable region is left alone.
 * 4. An open modal dialog anywhere on the page also wins, even when focus has not moved into it.
 */
export function shouldExitFocusOnEscape(e: Pick<KeyboardEvent, 'key' | 'defaultPrevented' | 'target'>): boolean {
  if (e.key !== 'Escape' || e.defaultPrevented) return false;
  const target = e.target;
  if (target instanceof Element && target.closest(OWNS_ESCAPE)) return false;
  if (document.querySelector('[role="dialog"][aria-modal="true"], [role="menu"]')) return false;
  return true;
}

/**
 * Registers the Esc-to-exit listener while focus mode is on.
 * @param active Whether focus mode is on.
 * @param exit Called to leave focus mode.
 * @remarks
 * Steps:
 * 1. Do nothing (no listener) while inactive.
 * 2. Otherwise listen for keydown on the document and call `exit` when {@link shouldExitFocusOnEscape} allows it.
 * 3. Remove the listener when focus turns off or the page unmounts.
 */
export function useFocusEscape(active: boolean, exit: () => void): void {
  useEffect(() => {
    if (!active) return;
    /** Leaves focus mode on an unclaimed Esc. */
    const onKey = (e: KeyboardEvent) => {
      if (shouldExitFocusOnEscape(e)) exit();
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [active, exit]);
}
