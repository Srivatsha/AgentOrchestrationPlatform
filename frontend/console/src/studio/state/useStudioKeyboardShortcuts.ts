// File: useStudioKeyboardShortcuts.ts
// Window-level keyboard shortcuts for the Studio canvas. An ops tool that people live in needs the
// editing keys diagramming tools have taught everyone (Delete, Ctrl+Z/Y, Ctrl+C/V/D/A, arrows to
// nudge) - and the arrow-key nudge doubles as the keyboard equivalent of dragging, closing an
// accessibility gap (drag-to-reposition was pointer-only).
//
// Split in two on purpose: `resolveShortcut` is a pure key-event -> command mapping (unit-tested
// without a DOM), and the hook only adds the listener, the "is the user typing?" guard, and dispatch
// to caller-supplied handlers. The handlers own the actual edits so they stay one undo step each.

import { useEffect, useRef } from 'react';

/** Every command a shortcut can trigger. */
export type ShortcutCommand =
  | { readonly kind: 'delete' }
  | { readonly kind: 'undo' }
  | { readonly kind: 'redo' }
  | { readonly kind: 'copy' }
  | { readonly kind: 'paste' }
  | { readonly kind: 'duplicate' }
  | { readonly kind: 'selectAll' }
  | { readonly kind: 'escape' }
  | { readonly kind: 'find' }
  | { readonly kind: 'nudge'; readonly direction: 'left' | 'right' | 'up' | 'down'; readonly coarse: boolean };

/** The subset of KeyboardEvent the mapping reads (lets tests pass plain objects). */
export interface KeyLike {
  readonly key: string;
  readonly ctrlKey: boolean;
  readonly metaKey: boolean;
  readonly shiftKey: boolean;
  readonly altKey: boolean;
}

/**
 * Maps a key press to a command, or null when it is not a Studio shortcut.
 *
 * Ctrl and Cmd are treated alike (so macOS works). Ctrl+Z is undo, Ctrl+Shift+Z and Ctrl+Y are redo.
 * Alt-modified keys are never shortcuts (they are browser/OS accelerators). Arrow keys nudge only
 * when unmodified apart from Shift (Shift = coarse), so Ctrl+Arrow stays available to the browser.
 */
export function resolveShortcut(e: KeyLike): ShortcutCommand | null {
  if (e.altKey) return null;
  const mod = e.ctrlKey || e.metaKey;
  const key = e.key.length === 1 ? e.key.toLowerCase() : e.key;

  if (mod) {
    switch (key) {
      case 'z':
        return e.shiftKey ? { kind: 'redo' } : { kind: 'undo' };
      case 'y':
        return { kind: 'redo' };
      case 'c':
        return { kind: 'copy' };
      case 'v':
        return { kind: 'paste' };
      case 'd':
        return { kind: 'duplicate' };
      case 'a':
        return { kind: 'selectAll' };
      case 'f':
        return { kind: 'find' };
      default:
        return null;
    }
  }

  switch (key) {
    case 'Delete':
    case 'Backspace':
      return { kind: 'delete' };
    case 'Escape':
      return { kind: 'escape' };
    case 'ArrowLeft':
      return { kind: 'nudge', direction: 'left', coarse: e.shiftKey };
    case 'ArrowRight':
      return { kind: 'nudge', direction: 'right', coarse: e.shiftKey };
    case 'ArrowUp':
      return { kind: 'nudge', direction: 'up', coarse: e.shiftKey };
    case 'ArrowDown':
      return { kind: 'nudge', direction: 'down', coarse: e.shiftKey };
    default:
      return null;
  }
}

/** True when the event target is somewhere the user is typing (or inside a modal), where canvas shortcuts must stay out of the way. */
export function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  if (target.isContentEditable) return true;
  const tag = target.tagName;
  if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return true;
  return target.closest('[role="dialog"]') !== null;
}

/**
 * Handlers for each command. Return `true` if the command did something - only then is the browser's
 * default prevented, so e.g. an arrow key with nothing selected still scrolls the canvas and Ctrl+C
 * with no selection still copies highlighted text.
 */
export type ShortcutHandlers = { readonly [K in ShortcutCommand['kind']]?: (command: Extract<ShortcutCommand, { kind: K }>) => boolean };

/**
 * Installs the shortcuts on `window` while mounted. Handlers are read through a ref so the listener
 * is attached once and always calls the latest closures (fresh graph/selection) without re-binding
 * on every render.
 */
export function useStudioKeyboardShortcuts(handlers: ShortcutHandlers, enabled = true): void {
  const handlersRef = useRef(handlers);
  handlersRef.current = handlers;

  useEffect(() => {
    if (!enabled) return;
    /** Routes a shortcut to its action, ignoring keys typed into a field or dialog. */
    function onKeyDown(e: KeyboardEvent) {
      if (e.defaultPrevented || isEditableTarget(e.target)) return;
      const command = resolveShortcut(e);
      if (!command) return;
      const handler = handlersRef.current[command.kind] as ((c: ShortcutCommand) => boolean) | undefined;
      if (handler?.(command)) {
        e.preventDefault();
      }
    }
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [enabled]);
}
