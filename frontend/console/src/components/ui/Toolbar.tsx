/**
 * File: Toolbar.tsx
 * The shared toolbar: a labelled `role="toolbar"` strip of controls, with `ToolbarGroup` to
 * cluster related controls under a thin divider. Left and Right arrow keys move focus between the
 * controls (Home and End jump to the ends), while every control also stays reachable with Tab, so
 * it is operable by keyboard alone. This is the only place `role="toolbar"` is written.
 *
 * Updated 2026-11-08 (build-console-design-system review): onKeyDown has a doc comment.
 */
import type { KeyboardEvent, ReactNode } from 'react';

/** Everything in a toolbar that arrow keys may land on. */
const CONTROLS = 'button:not([disabled]), a[href], input:not([disabled]), select:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** Fields that need the arrow keys for their own caret or option movement. */
const OWN_ARROWS = 'input:not([type="checkbox"]):not([type="radio"]):not([type="button"]), select, textarea';

/**
 * Renders a toolbar.
 * @param label Accessible name, e.g. "Run filters". Required: an unnamed toolbar is unannounced.
 * @param children `ToolbarGroup`s and/or bare controls.
 * @param className Extra layout classes (margins, `justify-between`).
 * @remarks
 * Steps (arrow keys):
 * 1. Ignore the key when focus is in a text field or select, which use the arrows themselves.
 * 2. Collect the enabled controls in DOM order and find the focused one.
 * 3. Move to the next or previous (wrapping), or to the first or last for Home and End.
 */
export function Toolbar({ label, children, className = '' }: { label: string; children: ReactNode; className?: string }) {
  /**
   * Arrow-key focus movement between the toolbar's controls.
   * @param e The key event bubbling from a control inside the toolbar.
   * @remarks
   * Steps: see the component's remarks above; this is that sequence, run on every key press and
   * returning early for keys other than Left, Right, Home and End or for fields that own the arrows.
   */
  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) return;
    if ((e.target as HTMLElement).closest(OWN_ARROWS)) return;
    const controls = Array.from(e.currentTarget.querySelectorAll<HTMLElement>(CONTROLS));
    const index = controls.indexOf(e.target as HTMLElement);
    if (index < 0 || controls.length === 0) return;
    let next = index;
    if (e.key === 'ArrowRight') next = (index + 1) % controls.length;
    else if (e.key === 'ArrowLeft') next = (index - 1 + controls.length) % controls.length;
    else if (e.key === 'Home') next = 0;
    else next = controls.length - 1;
    e.preventDefault();
    controls[next].focus();
  }

  return (
    <div role="toolbar" aria-label={label} className={`toolbar ${className}`} onKeyDown={onKeyDown}>
      {children}
    </div>
  );
}

/**
 * A cluster of related controls inside a `Toolbar`, set off from its neighbours by a divider.
 * @param label Optional accessible name for the group.
 * @param children The controls.
 * @param className Extra layout classes.
 */
export function ToolbarGroup({ label, children, className = '' }: { label?: string; children: ReactNode; className?: string }) {
  return (
    <div role="group" aria-label={label} className={`toolbar-group ${className}`}>
      {children}
    </div>
  );
}
