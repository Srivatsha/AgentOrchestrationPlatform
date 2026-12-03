/**
 * File: AccessPage.access.test.tsx
 * Added 2026-12-02 (build-access-page). Proves the merged Access page and its surroundings:
 *  - the nav has exactly one "Access" item in Configure and no Users or Personas item;
 *  - the tabs follow `?tab=` and clicking a tab writes it back;
 *  - email and the Status column show only with `personas.manage`; without the assign and revoke codes the grid is read-only;
 *  - every old link redirects (/users, /personas and its tabs, /help/personas, /help/users);
 *  - no visible "persona" word remains on the rendered page (all three tabs), in the nav, or in the help index and pages,
 *    apart from the explicit allow-list of permission codes below (codes are identifiers, not wording).
 * Clients are faked; nothing touches the network.
 */
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { AccessPage } from './AccessPage';
import { AccessHelpRedirect, AccessRedirect } from './AccessRedirects';
import { NAV_GROUPS } from '@/app/navConfig';
import { visibleNavGroups } from '@/app/navVisibility';
import { GUIDE_PAGES, guideGroups } from '@/features/help/guide';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { FakeAdminUsersClient, FakePersonaClient } from '@/shared/test/fakeClients';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { PERMISSIONS } from '@/features/auth/permissions';

const ADMIN = { roleId: 'r1', name: 'Admin', permissionCodes: ['personas.manage', 'users.view', 'runs.view'] };
const VIEWER = { roleId: 'r2', name: 'Viewer', permissionCodes: ['runs.view'] };
const USERS = [
  { userId: 'u1', displayName: 'Alex Owner', email: 'alex@example.test', personas: [{ personaRoleId: 'r1', name: 'Admin' }], status: 'Active' },
  { userId: 'u2', displayName: 'Bo Chen', email: 'bo@example.test', personas: [], status: 'NoPersona' },
];

/** Permission codes and API names that may contain the word (identifiers, never wording); removed before the sweep. */
const ALLOWED = /\bpersonas?\.(manage|assign|revoke)\b/g;

/** Renders the Access page at a URL with the given permission codes. */
function renderAccess(entry: string, codes: readonly string[] = ALL_CODES) {
  return render(
    <MemoryRouter initialEntries={[entry]}>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ personaClient: new FakePersonaClient([ADMIN, VIEWER]), adminUsersClient: new FakeAdminUsersClient(USERS) }}>
          <AccessPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

/** Collects everything a person can see or hear on the page: text, aria labels, titles, placeholders, alt text. */
function visibleWords(root: HTMLElement): string {
  const parts: string[] = [root.textContent ?? ''];
  root.querySelectorAll('[aria-label],[title],[placeholder],[alt]').forEach((el) => {
    for (const a of ['aria-label', 'title', 'placeholder', 'alt']) parts.push(el.getAttribute(a) ?? '');
  });
  return parts.join('\n').replace(ALLOWED, '');
}

describe('nav', () => {
  it('has one Access item in Configure and no Users or Personas item', () => {
    const configure = visibleNavGroups(NAV_GROUPS, ALL_CODES).find((g) => g.key === 'configure')!;
    const labels = configure.items.map((i) => i.label);
    expect(labels.filter((l) => l === 'Access')).toHaveLength(1);
    expect(labels).not.toContain('Users');
    expect(labels).not.toContain('Personas');
    expect(configure.items.find((i) => i.label === 'Access')?.to).toBe('/access');
  });

  it('shows no persona wording in any label', () => {
    const labels = NAV_GROUPS.flatMap((g) => [g.label, ...g.items.map((i) => i.label)]);
    expect(labels.filter((l) => /\bpersonas?\b/i.test(l))).toEqual([]);
  });
});

describe('tabs follow ?tab=', () => {
  it('opens People by default and for ?tab=people', async () => {
    const { unmount } = renderAccess('/access');
    expect(await screen.findByTestId('persona-user-grid')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'People' })).toHaveAttribute('aria-selected', 'true');
    unmount();
    renderAccess('/access?tab=people');
    expect(await screen.findByTestId('persona-user-grid')).toBeInTheDocument();
  });

  it('opens Roles and permissions for ?tab=roles', async () => {
    renderAccess('/access?tab=roles');
    expect(await screen.findByTestId('persona-permission-grid')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Roles and permissions' })).toHaveAttribute('aria-selected', 'true');
  });

  it('opens Approval rule for ?tab=approvals', async () => {
    renderAccess('/access?tab=approvals');
    expect(await screen.findByRole('tab', { name: 'Approval rule' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByTestId('persona-user-grid')).toBeNull();
    expect(screen.queryByTestId('persona-permission-grid')).toBeNull();
  });

  it('clicking a tab switches to it', async () => {
    renderAccess('/access');
    fireEvent.click(await screen.findByRole('tab', { name: 'Roles and permissions' }));
    expect(await screen.findByTestId('persona-permission-grid')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'People' }));
    expect(await screen.findByTestId('persona-user-grid')).toBeInTheDocument();
  });
});

describe('email and status are for personas.manage only', () => {
  it('shows email under the name and a Status column to a caller holding personas.manage', async () => {
    renderAccess('/access', [PERMISSIONS.personasManage]);
    const grid = await screen.findByTestId('persona-user-grid');
    expect(within(grid).getByText('alex@example.test')).toBeInTheDocument();
    expect(within(grid).getByRole('columnheader', { name: 'Status' })).toBeInTheDocument();
    expect(within(grid).getByText('No role')).toBeInTheDocument();
    expect(within(grid).getByText('Active')).toBeInTheDocument();
  });

  it('shows neither email nor Status when the caller may list users but lacks the assign and revoke codes', async () => {
    // users.view maps to personas.manage, so a partial caller cannot be built from the matrix; render the grid as the page does for them.
    const { PersonaUserGrid } = await import('./PersonaUserGrid');
    render(<PersonaUserGrid users={USERS} personas={[ADMIN, VIEWER]} canManage={false} busyKey={null} onToggle={() => {}} />);
    const grid = screen.getByTestId('persona-user-grid');
    expect(within(grid).queryByText('alex@example.test')).toBeNull();
    expect(within(grid).queryByRole('columnheader', { name: 'Status' })).toBeNull();
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
  });

  it('shows a non-Admin no people list, no email and a read-only note', async () => {
    renderAccess('/access', []);
    expect(await screen.findByText(/do not allow assigning or revoking/)).toBeInTheDocument();
    expect(screen.queryByTestId('persona-user-grid')).toBeNull();
    expect(screen.queryByText('alex@example.test')).toBeNull();
  });
});

describe('old links redirect', () => {
  /** Shows the router's current path and search so a test can read where a redirect ended. */
  function Where() {
    const l = useLocation();
    return <p data-testid="where">{`${l.pathname}${l.search}${l.hash}`}</p>;
  }

  /** Renders the redirect routes at one entry URL. */
  function go(entry: string) {
    render(
      <MemoryRouter initialEntries={[entry]}>
        <Routes>
          <Route path="/users" element={<AccessRedirect />} />
          <Route path="/personas" element={<AccessRedirect />} />
          <Route path="/help/personas" element={<AccessHelpRedirect />} />
          <Route path="/help/users" element={<AccessHelpRedirect />} />
          <Route path="*" element={<Where />} />
        </Routes>
      </MemoryRouter>,
    );
    return screen.getByTestId('where').textContent;
  }

  it.each([
    ['/users', '/access?tab=people'],
    ['/personas', '/access?tab=people'],
    ['/personas?tab=users', '/access?tab=people'],
    ['/personas?tab=permissions', '/access?tab=roles'],
    ['/personas?tab=approvals', '/access?tab=approvals'],
    ['/help/personas', '/help/access'],
    ['/help/users', '/help/access'],
    ['/help/personas#approval-rule', '/help/access#approval-rule'],
  ])('%s goes to %s', (from, to) => {
    expect(go(from)).toBe(to);
  });
});

describe('no visible "persona" wording', () => {
  it.each(['/access', '/access?tab=roles', '/access?tab=approvals'])('the rendered Access page at %s says roles, not personas', async (entry) => {
    const { container } = renderAccess(entry);
    await screen.findByRole('heading', { level: 1, name: 'Access' });
    await new Promise((r) => setTimeout(r, 50));
    expect(visibleWords(container)).not.toMatch(/\bpersonas?\b/i);
  });

  it('the Access page dialog and read-only wording are clean', async () => {
    const { container } = renderAccess('/access', []);
    await screen.findByText(/do not allow assigning or revoking/);
    expect(visibleWords(container)).not.toMatch(/\bpersonas?\b/i);
  });

  it('the help index (group names, titles and headings) has no persona wording and lists one Access page', () => {
    const words = guideGroups().flatMap((g) => [g.label, ...g.pages.flatMap((p) => [p.title, ...p.headings.map((h) => h.text)])]);
    expect(words.filter((w) => /\bpersonas?\b/i.test(w))).toEqual([]);
    expect(GUIDE_PAGES.filter((p) => p.slug === 'access')).toHaveLength(1);
    expect(GUIDE_PAGES.find((p) => p.title === 'Access')?.headings.map((h) => h.text)).toEqual(
      expect.arrayContaining(['People', 'Roles and permissions', 'Approval rule']),
    );
    expect(GUIDE_PAGES.map((p) => p.slug)).not.toContain('personas');
    expect(GUIDE_PAGES.map((p) => p.slug)).not.toContain('users');
  });

  it('no help page text says persona (apart from permission codes)', () => {
    const offenders = GUIDE_PAGES.filter((p) => /\bpersonas?\b/i.test(p.markdown.replace(ALLOWED, ''))).map((p) => p.slug);
    expect(offenders).toEqual([]);
  });

  it('no help page links to the removed /help/personas or /help/users pages', () => {
    const offenders = GUIDE_PAGES.filter((p) => /\(\/help\/(personas|users)[)#]/.test(p.markdown)).map((p) => p.slug);
    expect(offenders).toEqual([]);
  });
});
