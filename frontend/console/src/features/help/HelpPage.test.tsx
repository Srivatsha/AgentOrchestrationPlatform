/**
 * File: HelpPage.test.tsx
 * Proves the in-app guide page: the table of contents follows the nav groups and marks the open page,
 * the search box finds pages and headings, a deep link scrolls to its section, an unknown page says so,
 * and the page is open to a signed-in user who holds no permissions at all.
 */
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { HelpPage } from './HelpPage';
import { RouteGuard } from '@/features/auth/RouteGuard';
import { AuthContextTestHarness } from '@/features/auth/testHarness';

const SESSION = { userId: 'user-1', tenantId: 'tenant-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** Renders the help routes the way the router declares them, behind the no-permission guard. */
function renderHelp(path: string, permissions: readonly string[] = []) {
  return render(
    <AuthContextTestHarness session={SESSION} permissions={permissions}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          {['/help', '/help/:slug'].map((p) => (
            <Route
              key={p}
              path={p}
              element={
                <RouteGuard>
                  <HelpPage />
                </RouteGuard>
              }
            />
          ))}
        </Routes>
      </MemoryRouter>
    </AuthContextTestHarness>,
  );
}

describe('HelpPage', () => {
  beforeEach(() => {
    Element.prototype.scrollIntoView = vi.fn();
  });

  it('is open to a signed-in user with no permissions and shows the default page', () => {
    renderHelp('/help', []);
    expect(screen.getByRole('heading', { level: 1, name: 'Help' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 2, name: 'Getting started' })).toBeInTheDocument();
  });

  it('lists the contents by nav group and marks the open page', () => {
    renderHelp('/help/runs');
    const toc = screen.getByRole('navigation', { name: 'Help contents' });
    for (const group of ['Overview', 'Build', 'Release', 'Execution', 'Configure']) expect(within(toc).getByText(group)).toBeInTheDocument();
    expect(within(toc).getByRole('link', { name: 'Runs' })).toHaveAttribute('aria-current', 'page');
    expect(within(toc).getByRole('link', { name: 'Approvals' })).not.toHaveAttribute('aria-current');
    // The open page also lists its own sections as deep links.
    expect(within(toc).getByRole('link', { name: 'Cancel' })).toHaveAttribute('href', '/help/runs#cancel');
  });

  it('searches titles and headings and links the results', async () => {
    renderHelp('/help');
    await userEvent.type(screen.getByLabelText('Search the guide'), 'cancel');
    const results = screen.getByRole('navigation', { name: 'Search results' });
    expect(within(results).getByRole('link', { name: /^Cancel/ })).toHaveAttribute('href', '/help/runs#cancel');
    expect(screen.queryByRole('navigation', { name: 'Help contents' })).not.toBeInTheDocument();
  });

  it('says so when nothing matches the search', async () => {
    renderHelp('/help');
    await userEvent.type(screen.getByLabelText('Search the guide'), 'zzzzqqq');
    expect(screen.getByRole('status')).toHaveTextContent('No titles or headings match');
  });

  it('scrolls to the section named by a deep link', () => {
    renderHelp('/help/runs#cancel');
    const section = screen.getByRole('heading', { level: 3, name: 'Cancel' });
    expect(section).toHaveAttribute('id', 'cancel');
    const scroll = Element.prototype.scrollIntoView as ReturnType<typeof vi.fn>;
    expect(scroll).toHaveBeenCalled();
    expect(scroll.mock.contexts[0]).toBe(section);
  });

  it('shows a helpful empty state for an unknown page', () => {
    renderHelp('/help/not-a-page');
    expect(screen.getByText('That help page does not exist')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Go to Getting started' })).toHaveAttribute('href', '/help/getting-started');
  });

  it('sends a signed-out visitor to sign in rather than showing the guide', () => {
    render(
      <AuthContextTestHarness session={null}>
        <MemoryRouter initialEntries={['/help']}>
          <Routes>
            <Route path="/login" element={<p>login page</p>} />
            <Route
              path="/help"
              element={
                <RouteGuard>
                  <HelpPage />
                </RouteGuard>
              }
            />
          </Routes>
        </MemoryRouter>
      </AuthContextTestHarness>,
    );
    expect(screen.getByText('login page')).toBeInTheDocument();
  });
});
