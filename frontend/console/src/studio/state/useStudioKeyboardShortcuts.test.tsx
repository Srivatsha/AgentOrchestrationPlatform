// File: useStudioKeyboardShortcuts.test.tsx
// Proves the key -> command mapping, the "is the user typing?" guard, and that the hook only
// suppresses the browser default when a handler actually acted.

import { render } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { isEditableTarget, resolveShortcut, useStudioKeyboardShortcuts, type ShortcutHandlers } from './useStudioKeyboardShortcuts';

const key = (k: string, mods: Partial<{ ctrlKey: boolean; metaKey: boolean; shiftKey: boolean; altKey: boolean }> = {}) => ({
  key: k,
  ctrlKey: false,
  metaKey: false,
  shiftKey: false,
  altKey: false,
  ...mods,
});

describe('resolveShortcut', () => {
  it('maps undo/redo including Ctrl+Shift+Z, Ctrl+Y and Cmd', () => {
    expect(resolveShortcut(key('z', { ctrlKey: true }))).toEqual({ kind: 'undo' });
    expect(resolveShortcut(key('z', { metaKey: true }))).toEqual({ kind: 'undo' });
    expect(resolveShortcut(key('Z', { ctrlKey: true, shiftKey: true }))).toEqual({ kind: 'redo' });
    expect(resolveShortcut(key('y', { ctrlKey: true }))).toEqual({ kind: 'redo' });
  });

  it('maps clipboard, duplicate, select-all, find', () => {
    expect(resolveShortcut(key('c', { ctrlKey: true }))).toEqual({ kind: 'copy' });
    expect(resolveShortcut(key('v', { ctrlKey: true }))).toEqual({ kind: 'paste' });
    expect(resolveShortcut(key('d', { ctrlKey: true }))).toEqual({ kind: 'duplicate' });
    expect(resolveShortcut(key('a', { ctrlKey: true }))).toEqual({ kind: 'selectAll' });
    expect(resolveShortcut(key('f', { ctrlKey: true }))).toEqual({ kind: 'find' });
  });

  it('maps delete, backspace, escape', () => {
    expect(resolveShortcut(key('Delete'))).toEqual({ kind: 'delete' });
    expect(resolveShortcut(key('Backspace'))).toEqual({ kind: 'delete' });
    expect(resolveShortcut(key('Escape'))).toEqual({ kind: 'escape' });
  });

  it('maps arrows to a 10-unit nudge and Shift+arrow to the coarse 50-unit nudge', () => {
    expect(resolveShortcut(key('ArrowLeft'))).toEqual({ kind: 'nudge', direction: 'left', coarse: false });
    expect(resolveShortcut(key('ArrowDown', { shiftKey: true }))).toEqual({ kind: 'nudge', direction: 'down', coarse: true });
  });

  it('leaves unrelated keys, Ctrl+Arrow, and Alt chords to the browser', () => {
    expect(resolveShortcut(key('x'))).toBeNull();
    expect(resolveShortcut(key('ArrowLeft', { ctrlKey: true }))).toBeNull();
    expect(resolveShortcut(key('z', { ctrlKey: true, altKey: true }))).toBeNull();
    expect(resolveShortcut(key('s', { ctrlKey: true }))).toBeNull();
  });
});

describe('isEditableTarget', () => {
  it('treats inputs, textareas, selects, contenteditable and dialogs as typing contexts', () => {
    expect(isEditableTarget(document.createElement('input'))).toBe(true);
    expect(isEditableTarget(document.createElement('textarea'))).toBe(true);
    expect(isEditableTarget(document.createElement('select'))).toBe(true);
    const editable = document.createElement('div');
    editable.contentEditable = 'true';
    // jsdom does not compute isContentEditable from the attribute; mirror what a browser reports.
    Object.defineProperty(editable, 'isContentEditable', { value: true });
    expect(isEditableTarget(editable)).toBe(true);

    const dialog = document.createElement('div');
    dialog.setAttribute('role', 'dialog');
    const inner = document.createElement('button');
    dialog.appendChild(inner);
    expect(isEditableTarget(inner)).toBe(true);
  });

  it('does not treat a plain element or null as editable', () => {
    expect(isEditableTarget(document.createElement('div'))).toBe(false);
    expect(isEditableTarget(null)).toBe(false);
  });
});

function Harness({ handlers }: { handlers: ShortcutHandlers }) {
  useStudioKeyboardShortcuts(handlers);
  return <input data-testid="field" />;
}

function press(target: EventTarget, init: KeyboardEventInit): KeyboardEvent {
  const event = new KeyboardEvent('keydown', { bubbles: true, cancelable: true, ...init });
  target.dispatchEvent(event);
  return event;
}

describe('useStudioKeyboardShortcuts', () => {
  it('calls the handler and prevents default only when the handler reports it acted', () => {
    const del = vi.fn(() => true);
    const nudge = vi.fn(() => false);
    render(<Harness handlers={{ delete: del, nudge }} />);

    expect(press(document.body, { key: 'Delete' }).defaultPrevented).toBe(true);
    expect(del).toHaveBeenCalledTimes(1);

    // Nothing selected -> handler returns false -> the arrow key keeps scrolling the page.
    expect(press(document.body, { key: 'ArrowRight' }).defaultPrevented).toBe(false);
    expect(nudge).toHaveBeenCalledWith({ kind: 'nudge', direction: 'right', coarse: false });
  });

  it('ignores keys pressed while typing in an input', () => {
    const del = vi.fn(() => true);
    const { getByTestId } = render(<Harness handlers={{ delete: del }} />);
    const event = press(getByTestId('field'), { key: 'Backspace' });
    expect(del).not.toHaveBeenCalled();
    expect(event.defaultPrevented).toBe(false);
  });

  it('always calls the latest handlers (no stale closure after re-render)', () => {
    const first = vi.fn(() => true);
    const second = vi.fn(() => true);
    const { rerender } = render(<Harness handlers={{ escape: first }} />);
    rerender(<Harness handlers={{ escape: second }} />);
    press(document.body, { key: 'Escape' });
    expect(first).not.toHaveBeenCalled();
    expect(second).toHaveBeenCalledTimes(1);
  });
});
