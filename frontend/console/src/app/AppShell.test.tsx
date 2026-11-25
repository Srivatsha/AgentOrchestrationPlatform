/**
 * File: AppShell.test.tsx
 * Proves the shell chrome: the sidebar user label and header tenant badge show the resolved names
 * (or the raw ids as the fallback), the grouped nav comes from the one definition, gated links follow
 * the permission codes, and a failed permission lookup is announced and hides gated links. The real
 * session/me call itself is tested in AuthContext.test.tsx.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import type { ISecretHealthClient, SecretHealthItem } from '@/shared/api/ISecretHealthClient';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AppShell, currentProjectScope, scopedNavTarget } from './AppShell';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { PermissionState, SessionNames } from '@/features/auth/AuthContext';
import { TenantProvider } from '@/features/auth/TenantContext';
import { ClientProvider } from '@/shared/api/ClientProvider';

const SESSION = {
  userId: '11111111-1111-1111-1111-111111111111',
  tenantId: '22222222-2222-2222-2222-222222222222',
  expiresAtUtc: new Date('2099-01-01T00:00:00Z'),
};

/** Every permission code the nav gates on; who sees which link is covered in navVisibility.test.ts. */
const ALL_CODES = [PERMISSIONS.runsView, PERMISSIONS.workflowsView, PERMISSIONS.approvalsResolve];

/** Renders the shell inside a router and auth provider, as the app does. */
function renderShell(options: { permissions?: readonly string[] | PermissionState; names?: SessionNames } = {}) {
  return render(
    <AuthContextTestHarness session={SESSION} permissions={options.permissions ?? ALL_CODES} names={options.names}>
      {/* ClientProvider is needed because the shell's pages and header call client hooks. */}
      <ClientProvider>
        <TenantProvider>
            <MemoryRouter initialEntries={['/dashboard']}>
              <Routes>
                <Route path="/" element={<AppShell />}>
                  <Route path="dashboard" element={<div>Dashboard content</div>} />
                </Route>
              </Routes>
            </MemoryRouter>
        </TenantProvider>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('AppShell', () => {
  it('renders the raw userId/tenantId as a fallback while the names are unresolved', () => {
    renderShell();

    expect(screen.getByText(SESSION.userId)).toBeInTheDocument();
    expect(screen.getByText(SESSION.tenantId)).toBeInTheDocument();
  });

  it('shows the resolved names instead of the raw ids once the profile is known', () => {
    renderShell({ names: { tenantName: 'Acme Corp', userDisplayName: 'Jane Operator' } });

    expect(screen.getByText('Jane Operator')).toBeInTheDocument();
    expect(screen.getByText('Acme Corp')).toBeInTheDocument();
    expect(screen.queryByText(SESSION.userId)).not.toBeInTheDocument();
    expect(screen.queryByText(SESSION.tenantId)).not.toBeInTheDocument();
  });

  it('hides permission-gated links while permissions load and says so when the lookup failed', () => {
    const loading = renderShell({ permissions: { status: 'loading' } });
    const labels = () => Array.from(screen.getByRole('navigation', { name: 'Primary' }).querySelectorAll('a')).map((el) => el.textContent);
    expect(labels()).toEqual(['Projects', 'Personas']);
    expect(screen.queryByText('Permissions unavailable')).not.toBeInTheDocument();
    loading.unmount();

    renderShell({ permissions: { status: 'failed' } });
    expect(labels()).toEqual(['Projects', 'Personas']);
    expect(screen.getByRole('alert')).toHaveTextContent('Permissions unavailable');
  });

  it('renders the grouped nav from the one nav definition, in the owner-decided order', () => {
    renderShell();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    const groups = Array.from(nav.querySelectorAll('div.uppercase')).map((el) => el.textContent);
    expect(groups).toEqual(['Overview', 'Build', 'Release', 'Execution', 'Configure']);
    const links = Array.from(nav.querySelectorAll('a')).map((el) => el.textContent);
    expect(links).toEqual(['Dashboard', 'Workflow Studio', 'Environments', 'Runs', 'Approvals', 'Projects', 'Personas']);
    expect(screen.getByRole('link', { name: 'Runs' })).toHaveAttribute('href', '/runs');
  });

  it('styles the nav the same in light and dark from tokens: small uppercase group headings with a divider above all but the first, a visible icon on every item, a soft brand fill with a bar on the active one', () => {
    renderShell();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    // Headings: 10.5px, bold, uppercase, letter-spaced, muted; groups are separated by a thin divider (none above the first).
    const headings = Array.from(nav.querySelectorAll('div.uppercase'));
    expect(headings.length).toBe(5);
    for (const h of headings) expect(h.className).toMatch(/text-nav-heading.*font-bold.*uppercase.*tracking-\[0\.1em\].*text-ink-muted/);
    const groups = Array.from(nav.querySelectorAll('[data-nav-group]'));
    for (const g of groups) expect(g.className).toMatch(/border-t.*first:border-t-0/);
    // Every item has an icon (a decorative svg) in a muted-grey wrapper, and a label.
    const links = Array.from(nav.querySelectorAll('a'));
    for (const link of links) {
      const icon = link.querySelector('svg');
      expect(icon, link.textContent ?? '').not.toBeNull();
      expect(icon?.parentElement).toHaveAttribute('aria-hidden', 'true');
      expect(link.className).toMatch(/text-nav-item/);
    }
    // The current page: aria-current, the soft fill, brand text, a 3px bar, and a brand-coloured icon; the others are plain ink with a muted icon.
    const active = screen.getByRole('link', { name: 'Dashboard' });
    expect(active).toHaveAttribute('aria-current', 'page');
    expect(active.className).toMatch(/bg-accent-wash/);
    expect(active.className).toMatch(/text-accent-text/);
    expect(active.className).toMatch(/font-semibold/);
    expect(active.className).toMatch(/inset_3px_0_0_0/);
    expect(active.querySelector('svg')?.parentElement?.className).toMatch(/text-accent-text/);
    const other = screen.getByRole('link', { name: 'Runs' });
    expect(other).not.toHaveAttribute('aria-current');
    expect(other.className).toMatch(/text-ink\b/);
    expect(other.className).toMatch(/hover:bg-surface-2/);
    expect(other.querySelector('svg')?.parentElement?.className).toMatch(/text-ink-muted/);
    expect(other.querySelector('svg')?.parentElement?.className).toMatch(/group-hover:text-ink/);
  });

  it('frames the page with the application header and footer, the footer outside the main content area', () => {
    renderShell();
    expect(screen.getByRole('banner')).toBeInTheDocument();
    const footer = screen.getByRole('contentinfo');
    expect(footer).toBeInTheDocument();
    expect(screen.getByRole('main')).not.toContainElement(footer);
  });
});

describe('AppShell nav and the project scope', () => {
  it('builds scoped nav targets from the current page', () => {
    expect(currentProjectScope('/queues', '?projectId=p1')).toBe('p1');
    expect(currentProjectScope('/projects/p2', '?tab=assets')).toBe('p2');
    expect(currentProjectScope('/personas', '')).toBeNull();
    expect(scopedNavTarget('/dashboard', true, 'p1')).toBe('/dashboard?projectId=p1');
    expect(scopedNavTarget('/projects', true, 'p 1')).toBe('/projects/p%201');
    expect(scopedNavTarget('/personas', undefined, 'p1')).toBe('/personas');
    expect(scopedNavTarget('/runs', true, null)).toBe('/runs');
  });

  it('carries the current project on links to scoped pages only', () => {
    render(
      <AuthContextTestHarness session={SESSION} permissions={ALL_CODES}>
        <ClientProvider>
          <TenantProvider>
            <MemoryRouter initialEntries={['/queues?projectId=p1']}>
              <Routes>
                <Route path="/" element={<AppShell />}>
                  <Route path="queues" element={<div>Queues content</div>} />
                </Route>
              </Routes>
            </MemoryRouter>
          </TenantProvider>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
    expect(screen.getByRole('link', { name: 'Dashboard' })).toHaveAttribute('href', '/dashboard?projectId=p1');
    expect(screen.getByRole('link', { name: 'Runs' })).toHaveAttribute('href', '/runs?projectId=p1');
    expect(screen.getByRole('link', { name: 'Projects' })).toHaveAttribute('href', '/projects/p1');
    expect(screen.getByRole('link', { name: 'Personas' })).toHaveAttribute('href', '/personas');
    expect(screen.getByRole('link', { name: 'Approvals' })).toHaveAttribute('href', '/approvals');
  });

  /** Renders the shell for an Admin who sees Models, with a faked secret-health client. */
  function renderWithSecretHealth(items: SecretHealthItem[], codes: readonly string[] = [PERMISSIONS.personasManage, PERMISSIONS.llmSettingsManage]) {
    const getSecretHealth = vi.fn(() => Promise.resolve(items));
    const client: ISecretHealthClient = { getSecretHealth };
    render(
      <AuthContextTestHarness session={SESSION} permissions={codes}>
        <ClientProvider clients={{ secretHealthClient: client }}>
          <TenantProvider>
            <MemoryRouter initialEntries={['/dashboard']}>
              <Routes>
                <Route path="/" element={<AppShell />}>
                  <Route path="dashboard" element={<div>Dashboard content</div>} />
                </Route>
              </Routes>
            </MemoryRouter>
          </TenantProvider>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
    return getSecretHealth;
  }

  it('marks Configure > Models for an Admin when a key needs rotating, from any page', async () => {
    renderWithSecretHealth([{ name: 'llm/provider-kek-ring', state: 'RotationNeeded', reason: 'SingleKeyOnly' }]);
    expect(await screen.findByRole('link', { name: /^Models\s*\(key rotation needed\)$/ })).toBeInTheDocument();
  });

  it('says refused on the Models link when a key refresh was refused', async () => {
    renderWithSecretHealth([
      { name: 'a', state: 'RotationNeeded', reason: 'KeyTooOld' },
      { name: 'b', state: 'RefusedRefresh', reason: 'UnlistedActivation' },
    ]);
    expect(await screen.findByRole('link', { name: /^Models\s*\(key refresh refused\)$/ })).toBeInTheDocument();
  });

  it('leaves the Models link plain when every secret is Ok', async () => {
    const fn = renderWithSecretHealth([{ name: 'llm/provider-kek-ring', state: 'Ok', reason: 'None' }]);
    await waitFor(() => expect(fn).toHaveBeenCalled());
    expect(screen.getByRole('link', { name: 'Models' })).toBeInTheDocument();
  });

  it('makes no secret-health request for someone who is not an Admin', async () => {
    const fn = renderWithSecretHealth([{ name: 'a', state: 'RotationNeeded', reason: 'KeyTooOld' }], [PERMISSIONS.llmSettingsManage]);
    await new Promise<void>((r) => setTimeout(r, 20));
    expect(fn).not.toHaveBeenCalled();
    expect(screen.getByRole('link', { name: 'Models' })).toBeInTheDocument();
  });
});
