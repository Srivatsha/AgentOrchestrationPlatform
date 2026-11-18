/**
 * File: themePreference.test.tsx
 * Proves the theme choice: Light and Dark set `data-theme` on `<html>`, System removes it, the choice is read back
 * from storage (as after a reload), blocked storage never throws, and the user menu offers the three choices.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { UserMenu } from '../components/chrome/UserMenu';
import { applyTheme, initTheme, readThemePreference, saveAndApplyTheme, THEME_STORAGE_KEY } from './themePreference';

beforeEach(() => {
  localStorage.clear();
  document.documentElement.removeAttribute('data-theme');
});
afterEach(() => vi.restoreAllMocks());

describe('themePreference', () => {
  it('sets data-theme for Light and Dark and removes it for System', () => {
    applyTheme('dark');
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
    applyTheme('light');
    expect(document.documentElement).toHaveAttribute('data-theme', 'light');
    applyTheme('system');
    expect(document.documentElement).not.toHaveAttribute('data-theme');
  });

  it('remembers the choice and re-applies it on a fresh start', () => {
    saveAndApplyTheme('dark');
    expect(localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
    document.documentElement.removeAttribute('data-theme');
    initTheme();
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
    saveAndApplyTheme('system');
    initTheme();
    expect(document.documentElement).not.toHaveAttribute('data-theme');
  });

  it('defaults to System when nothing valid is stored', () => {
    expect(readThemePreference()).toBe('system');
    localStorage.setItem(THEME_STORAGE_KEY, 'purple');
    expect(readThemePreference()).toBe('system');
  });

  it('does not throw when storage is blocked, and still applies the choice', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    expect(() => readThemePreference()).not.toThrow();
    expect(() => saveAndApplyTheme('dark')).not.toThrow();
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
    expect(() => initTheme()).not.toThrow();
  });
});

describe('UserMenu theme choice', () => {
  it('offers System, Light and Dark, marks the current one, and applies a choice', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter>
        <UserMenu name="Jane" onSignOut={() => {}} />
      </MemoryRouter>,
    );
    await user.click(screen.getByRole('button', { name: /jane/i }));
    expect(screen.getByRole('menuitemradio', { name: /system/i })).toHaveAttribute('aria-checked', 'true');
    await user.click(screen.getByRole('menuitemradio', { name: /dark/i }));
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
    expect(screen.getByRole('menuitemradio', { name: /dark/i })).toHaveAttribute('aria-checked', 'true');
    await user.click(screen.getByRole('menuitemradio', { name: /light/i }));
    expect(document.documentElement).toHaveAttribute('data-theme', 'light');
    expect(localStorage.getItem(THEME_STORAGE_KEY)).toBe('light');
  });
});
