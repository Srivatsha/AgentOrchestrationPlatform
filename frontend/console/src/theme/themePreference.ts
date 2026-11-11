/**
 * File: themePreference.ts
 * The viewer's colour-theme choice: System (follow the operating system), Light or Dark. The choice is
 * applied by setting or removing `data-theme` on `<html>`, which `design-tokens/tokens.css` already
 * understands (no attribute = follow `prefers-color-scheme`), and is remembered in `localStorage`.
 * Every storage access is wrapped in try/catch, so a browser with blocked storage still renders (the
 * choice then lasts until reload). `index.html` carries a tiny inline script that applies the stored
 * choice before first paint, using the same key and values as this module.
 *
 * With no stored choice the default is System, so the Console follows the operating system's light or dark setting
 * (owner decision 2026-11-11, replacing the Light-only direction of 2026-10-30).
 */

/** The three choices offered in the user menu. */
export type ThemePreference = 'system' | 'light' | 'dark';

/** The `localStorage` key; `index.html`'s inline script reads the same one. */
export const THEME_STORAGE_KEY = 'console.theme';

/** The choice used when nothing valid is stored. */
export const DEFAULT_THEME: ThemePreference = 'system';

/**
 * Narrows an unknown stored string to a theme choice.
 * @param value The raw stored value.
 * @returns True when it is one of the three choices.
 */
function isThemePreference(value: unknown): value is ThemePreference {
  return value === 'system' || value === 'light' || value === 'dark';
}

/**
 * Reads the remembered choice.
 * @returns The stored choice, or {@link DEFAULT_THEME} when none is stored, it is invalid, or storage is blocked.
 * @remarks
 * Steps:
 * 1. Read the key inside try/catch (blocked storage throws).
 * 2. Accept it only if it is one of the three known values; otherwise use the default.
 */
export function readThemePreference(): ThemePreference {
  try {
    const stored = localStorage.getItem(THEME_STORAGE_KEY);
    return isThemePreference(stored) ? stored : DEFAULT_THEME;
  } catch {
    return DEFAULT_THEME;
  }
}

/**
 * Applies a choice to the document.
 * @param theme The choice to apply.
 * @remarks
 * Steps:
 * 1. For System, remove `data-theme` so the tokens follow the operating system.
 * 2. For Light or Dark, set `data-theme` on `<html>` to force that theme.
 */
export function applyTheme(theme: ThemePreference): void {
  const root = document.documentElement;
  if (theme === 'system') root.removeAttribute('data-theme');
  else root.setAttribute('data-theme', theme);
}

/**
 * Applies a choice and remembers it.
 * @param theme The choice made in the user menu.
 * @remarks
 * Steps:
 * 1. Apply it to the document first, so the screen changes even if storage fails.
 * 2. Store it inside try/catch; blocked storage just means the choice is not remembered.
 */
export function saveAndApplyTheme(theme: ThemePreference): void {
  applyTheme(theme);
  try {
    localStorage.setItem(THEME_STORAGE_KEY, theme);
  } catch {
    // Best-effort only: the choice still applies for this page load.
  }
}

/** Applies the remembered choice; called at start-up (the inline script in `index.html` has already done so before first paint). */
export function initTheme(): void {
  applyTheme(readThemePreference());
}
