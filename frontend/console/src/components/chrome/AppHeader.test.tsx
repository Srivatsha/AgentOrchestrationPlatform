/**
 * File: AppHeader.test.tsx
 * Proves the application header: brand link to the Dashboard, tenant badge, environment badge from
 * config (with the production warning tone), the user menu (opens, Escape closes, Sign out fires) with its Help item (the
 * in-app guide, or the VITE_DOCS_URL override; moved from the header bar 2026-11-11), and the permissions-failed notice.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { AppHeaderView, type AppHeaderViewProps } from './AppHeader';
import { readAppInfo } from './appInfo';

/** Renders the presentational header with sensible defaults, overridable per test. */
function renderHeader(overrides: Partial<AppHeaderViewProps> = {}) {
  const props: AppHeaderViewProps = {
    info: readAppInfo({ VITE_ENVIRONMENT_NAME: 'Dev', VITE_DOCS_URL: 'https://docs.example.test' }),
    tenant: 'Acme Corp',
    user: 'Jane Operator',
    onSignOut: () => {},
    ...overrides,
  };
  return render(
    <MemoryRouter>
      <AppHeaderView {...props} />
    </MemoryRouter>,
  );
}

/** Opens the user menu so its Help item can be checked. */
async function openUserMenu() {
  await userEvent.setup().click(screen.getByRole('button', { name: /Jane Operator/ }));
}

describe('AppHeader', () => {
  it('puts the tenant on the right after the environment badge and before the user menu, with no Help link in the bar', () => {
    renderHeader();
    const brand = screen.getByRole('link', { name: 'Agent Orchestration home' });
    const env = screen.getByTitle('Environment');
    const tenant = screen.getByText('Acme Corp');
    const userMenu = screen.getByRole('button', { name: /jane operator/i });
    const follows = (a: Node, b: Node) => Boolean(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
    expect(follows(brand, env)).toBe(true);
    expect(follows(env, tenant)).toBe(true);
    expect(follows(tenant, userMenu)).toBe(true);
    expect(screen.queryByRole('link', { name: 'Help' })).not.toBeInTheDocument();
    expect(tenant.closest('div.ml-auto')).toBe(env.closest('div.ml-auto'));
  });

  it('shows the brand linked to the dashboard, the tenant, the environment, and Help in the user menu', async () => {
    renderHeader();
    expect(screen.getByRole('link', { name: 'Agent Orchestration home' })).toHaveAttribute('href', '/dashboard');
    expect(screen.getByText('Acme Corp')).toBeInTheDocument();
    expect(screen.getByText('Dev')).toBeInTheDocument();
    await openUserMenu();
    const help = screen.getByRole('menuitem', { name: 'Help' });
    expect(help).toHaveAttribute('href', 'https://docs.example.test');
    expect(help).toHaveAttribute('target', '_blank');
  });

  it('points Help at the in-app guide when no docs URL is set or it is blank, and hides the tenant when unknown', async () => {
    renderHeader({ info: readAppInfo({}), tenant: null });
    await openUserMenu();
    const help = screen.getByRole('menuitem', { name: 'Help' });
    expect(help).toHaveAttribute('href', '/help');
    expect(help).not.toHaveAttribute('target');
    expect(screen.queryByText('Acme Corp')).not.toBeInTheDocument();
  });

  it('treats a blank docs URL as unset', async () => {
    renderHeader({ info: readAppInfo({ VITE_DOCS_URL: '   ' }) });
    await openUserMenu();
    expect(screen.getByRole('menuitem', { name: 'Help' })).toHaveAttribute('href', '/help');
  });

  it('gives a production environment the warning tone', () => {
    renderHeader({ info: readAppInfo({ VITE_ENVIRONMENT_NAME: 'Production' }) });
    expect(screen.getByText('Production')).toHaveClass('text-warning');
  });

  it('opens the user menu, closes it with Escape, and signs out', async () => {
    const user = userEvent.setup();
    const onSignOut = vi.fn();
    renderHeader({ onSignOut });
    const button = screen.getByRole('button', { name: /Jane Operator/ });
    expect(button).toHaveAttribute('aria-expanded', 'false');

    await user.click(button);
    expect(screen.getByRole('menu', { name: 'User menu' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Help' })).toHaveFocus();

    await user.keyboard('{Escape}');
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    expect(button).toHaveFocus();

    await user.click(button);
    await user.click(screen.getByRole('menuitem', { name: 'Sign out' }));
    expect(onSignOut).toHaveBeenCalledOnce();
  });

  it('announces a failed permission lookup and hides the user menu without a session', () => {
    renderHeader({ permissionsFailed: true, user: null });
    expect(screen.getByRole('alert')).toHaveTextContent('Permissions unavailable');
    expect(screen.queryByRole('button', { name: /Jane/ })).not.toBeInTheDocument();
  });
});
