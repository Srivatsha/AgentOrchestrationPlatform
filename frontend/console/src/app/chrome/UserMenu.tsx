/**
 * File: UserMenu.tsx
 * The signed-in user's menu in the application header: a button showing the display name and
 * avatar initial that opens a small menu (Profile placeholder, Sign out). Follows the WAI-ARIA menu
 * button pattern: `aria-haspopup`/`aria-expanded`, Escape closes and returns focus, Up/Down move
 * between items, and a click outside closes it.
 * Updated 2026-11-11 (build-tenant-switcher): a Theme group (System / Light / Dark, radio items) sets the colour theme
 * through `theme/themePreference`, remembered in the browser.
 * Updated 2026-11-11 (owner direction): Help moved here from the header bar, as the first item after Profile. It
 * opens the in-app guide, or the `VITE_DOCS_URL` override, through the shared `DocsLink`.
 * Updated 2026-11-11 (build-console-brand): the trigger is styled for the red header band (header ink, darker-red hover, white focus ring).
 */
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { readThemePreference, saveAndApplyTheme, type ThemePreference } from '@/shared/theme/themePreference';
import { IconChevronDown, IconSignOut } from '@/shared/ui/icons';
import type { AppInfo } from './appInfo';
import { DocsLink } from './DocsLink';

/** The theme choices, in menu order. */
const THEME_CHOICES: ReadonlyArray<{ value: ThemePreference; label: string }> = [
  { value: 'system', label: 'System' },
  { value: 'light', label: 'Light' },
  { value: 'dark', label: 'Dark' },
];

/** Selector of every focusable menu entry (plain and radio items). */
const ENABLED_ITEMS = '[role="menuitem"]:not([aria-disabled="true"]), [role="menuitemradio"]';

/**
 * Renders the user menu.
 * @param name The label to show (display name, or the raw user id as a fallback).
 * @param fullId Full user id, shown as a tooltip.
 * @param onSignOut Called when Sign out is chosen.
 * @param docs Where Help points (`readAppInfo().docsUrl`); omitted, the menu has no Help item.
 * @remarks
 * Steps:
 * 1. The button toggles the menu; opening focuses the first item.
 * 2. Escape closes and refocuses the button; Up/Down/Home/End move between enabled items.
 * 3. A pointer-down outside the component closes it.
 * 4. Profile is a placeholder (disabled) until a profile page exists. Help follows it and closes the menu when chosen.
 * 5. The Theme group reads the remembered choice on mount; choosing one applies and stores it and keeps the menu open.
 */
export function UserMenu({
  name,
  fullId,
  onSignOut,
  docs,
}: {
  name: string;
  fullId?: string;
  onSignOut(): void;
  docs?: Pick<AppInfo, 'docsUrl' | 'docsIsExternal'>;
}) {
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuId = useId();
  const [theme, setTheme] = useState<ThemePreference>(readThemePreference);
  const initial = name.trim().charAt(0).toUpperCase() || '?';

  useEffect(() => {
    if (!open) return;
    rootRef.current?.querySelector<HTMLElement>(ENABLED_ITEMS)?.focus();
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
    const items = Array.from(e.currentTarget.querySelectorAll<HTMLElement>(ENABLED_ITEMS));
    const index = items.indexOf(document.activeElement as HTMLElement);
    let next = index;
    if (e.key === 'ArrowDown') next = (index + 1) % items.length;
    else if (e.key === 'ArrowUp') next = (index - 1 + items.length) % items.length;
    else if (e.key === 'Home') next = 0;
    else next = items.length - 1;
    e.preventDefault();
    items[next]?.focus();
  }

  /**
   * Applies and remembers a theme choice.
   * @param value The chosen theme.
   */
  function chooseTheme(value: ThemePreference) {
    saveAndApplyTheme(value);
    setTheme(value);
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
        className="header-control flex items-center gap-2 px-2 py-1 text-sm font-medium"
      >
        <span
          className="flex h-7 w-7 flex-none items-center justify-center rounded-full bg-header-badge-bg font-display text-sm font-semibold text-header-badge-ink"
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
          {docs && (
            <DocsLink
              info={docs}
              role="menuitem"
              onClick={() => setOpen(false)}
              className="flex w-full items-center gap-2 rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2"
            >
              Help
            </DocsLink>
          )}
          <div role="group" aria-label="Theme" className="my-1 border-y border-line py-1">
            <div className="px-2 pb-1 text-[11px] font-semibold uppercase tracking-wider text-ink-muted" aria-hidden="true">
              Theme
            </div>
            {THEME_CHOICES.map((choice) => (
              <button
                key={choice.value}
                type="button"
                role="menuitemradio"
                aria-checked={theme === choice.value}
                onClick={() => chooseTheme(choice.value)}
                className={`flex w-full items-center gap-2 rounded-sm px-2 py-1.5 text-left text-sm hover:bg-surface-2 ${
                  theme === choice.value ? 'font-semibold text-accent' : 'text-ink'
                }`}
              >
                <span className="w-3 flex-none" aria-hidden="true">
                  {theme === choice.value ? '\u2713' : ''}
                </span>
                {choice.label}
              </button>
            ))}
          </div>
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
