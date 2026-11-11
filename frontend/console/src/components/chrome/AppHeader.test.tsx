/**
 * File: AppHeader.test.tsx
 * Proves the application header: brand link to the Dashboard, tenant badge, environment badge from
 * config (with the production warning tone), the Help link (the in-app guide, or the VITE_DOCS_URL override), the user menu (opens,
 * Escape closes, Sign out fires), and the permissions-failed notice.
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

describe('AppHeader', () => {
  it('shows the brand linked to the dashboard, the tenant, the environment and a Help link', () => {
    renderHeader();
    expect(screen.getByRole('link', { name: 'Agent Orchestration home' })).toHaveAttribute('href', '/dashboard');
    expect(screen.getByText('Acme Corp')).toBeInTheDocument();
    expect(screen.getByText('Dev')).toBeInTheDocument();
    const help = screen.getByRole('link', { name: 'Help' });
    expect(help).toHaveAttribute('href', 'https://docs.example.test');
    expect(help).toHaveAttribute('target', '_blank');
  });

  it('points Help at the in-app guide when no docs URL is set or it is blank, and hides the tenant when unknown', () => {
    renderHeader({ info: readAppInfo({}), tenant: null });
    const help = screen.getByRole('link', { name: 'Help' });
    expect(help).toHaveAttribute('href', '/help');
    expect(help).not.toHaveAttribute('target');
    expect(screen.queryByText('Acme Corp')).not.toBeInTheDocument();
  });

  it('treats a blank docs URL as unset', () => {
    renderHeader({ info: readAppInfo({ VITE_DOCS_URL: '   ' }) });
    expect(screen.getByRole('link', { name: 'Help' })).toHaveAttribute('href', '/help');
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
    expect(screen.getByRole('menuitem', { name: 'Sign out' })).toHaveFocus();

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
