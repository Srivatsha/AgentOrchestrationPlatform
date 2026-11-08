/**
 * File: UserMenu.tsx
 * The signed-in user's menu in the application header: a button showing the display name and
 * avatar initial that opens a small menu (Profile placeholder, Sign out). Follows the WAI-ARIA menu
 * button pattern: `aria-haspopup`/`aria-expanded`, Escape closes and returns focus, Up/Down move
 * between items, and a click outside closes it.
 */
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { IconChevronDown, IconSignOut } from '../icons';

/**
 * Renders the user menu.
 * @param name The label to show (display name, or the raw user id as a fallback).
 * @param fullId Full user id, shown as a tooltip.
 * @param onSignOut Called when Sign out is chosen.
 * @remarks
 * Steps:
 * 1. The button toggles the menu; opening focuses the first item.
 * 2. Escape closes and refocuses the button; Up/Down/Home/End move between enabled items.
 * 3. A pointer-down outside the component closes it.
 * 4. Profile is a placeholder (disabled) until a profile page exists.
 */
export function UserMenu({ name, fullId, onSignOut }: { name: string; fullId?: string; onSignOut(): void }) {
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuId = useId();
  const initial = name.trim().charAt(0).toUpperCase() || '?';

  useEffect(() => {
    if (!open) return;
    rootRef.current?.querySelector<HTMLElement>('[role="menuitem"]:not([aria-disabled="true"])')?.focus();
    /** Closes the menu when the pointer goes down anywhere outside it. */
    function onPointerDown(e: PointerEvent) {
      if (!rootRef.current?.contains(e.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [open]);

  /** Handles Escape and arrow navigation while the menu is open. */
  function onMenuKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === 'Escape') {
      e.preventDefault();
      setOpen(false);
      buttonRef.current?.focus();
      return;
    }
    if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(e.key)) return;
    const items = Array.from(e.currentTarget.querySelectorAll<HTMLElement>('[role="menuitem"]:not([aria-disabled="true"])'));
    const index = items.indexOf(document.activeElement as HTMLElement);
    let next = index;
    if (e.key === 'ArrowDown') next = (index + 1) % items.length;
    else if (e.key === 'ArrowUp') next = (index - 1 + items.length) % items.length;
    else if (e.key === 'Home') next = 0;
    else next = items.length - 1;
    e.preventDefault();
    items[next]?.focus();
  }

  return (
    <div ref={rootRef} className="relative">
      <button
        ref={buttonRef}
        type="button"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        title={fullId}
        onClick={() => setOpen((o) => !o)}
        className="flex items-center gap-2 rounded-md px-2 py-1 text-sm font-medium text-ink hover:bg-surface-2"
      >
        <span
          className="flex h-7 w-7 flex-none items-center justify-center rounded-full bg-accent-tint font-display text-sm font-semibold text-accent"
          aria-hidden="true"
        >
          {initial}
        </span>
        <span className="hidden max-w-[10rem] truncate sm:inline">{name}</span>
        <IconChevronDown size={14} aria-hidden="true" />
      </button>
      {open && (
        <div
          id={menuId}
          role="menu"
          aria-label="User menu"
          onKeyDown={onMenuKeyDown}
          className="absolute right-0 z-40 mt-1 w-48 rounded-md border border-line bg-surface-raised p-1 shadow-md"
        >
          <button
            type="button"
            role="menuitem"
            aria-disabled="true"
            title="Profile is not available yet"
            className="flex w-full cursor-not-allowed items-center gap-2 rounded-sm px-2 py-1.5 text-left text-sm text-ink-muted"
          >
            Profile
          </button>
          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setOpen(false);
              onSignOut();
            }}
            className="flex w-full items-center gap-2 rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2"
          >
            <IconSignOut size={14} aria-hidden="true" />
            Sign out
          </button>
        </div>
      )}
    </div>
  );
}
