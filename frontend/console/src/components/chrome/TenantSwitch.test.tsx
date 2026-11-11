/**
 * File: TenantSwitch.test.tsx
 * Proves the header tenant menu through the real `AppHeader` container: the menu lists only the caller's
 * memberships and marks the current one, a single membership shows the plain badge with no menu, and
 * choosing another tenant calls the auth seam, clears the selected project and returns to the Dashboard.
 * Network is mocked at the HTTP layer (msw); the auth seam is a spy supplied by the test harness.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { mockServer } from '../../api/mocks/server';
import { AuthContextTestHarness } from '../../auth/testHarness';
import { TenantProvider } from '../../auth/TenantContext';
import { ClientProvider } from '../../clients/ClientProvider';
import { SelectedProjectProvider, useSelectedProject } from '../../projects/ProjectContext';
import { AppHeader } from './AppHeader';

const DEV = { tenantId: 'aaaa0000-0000-0000-0000-000000000001', tenantName: 'Dev Tenant', personas: ['Admin'], isCurrent: true };
const ACME = { tenantId: 'bbbb0000-0000-0000-0000-000000000002', tenantName: 'Acme Corp', personas: ['Viewer'], isCurrent: false };
const SESSION = { userId: 'u-1', tenantId: DEV.tenantId, expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** Shows the current path and the selected project, so a test can assert both. */
function Probe() {
  const { pathname } = useLocation();
  const { selectedProjectId, setSelectedProjectId } = useSelectedProject();
  return (
    <div>
      <output data-testid="path">{pathname}</output>
      <output data-testid="project">{selectedProjectId ?? 'none'}</output>
      <button onClick={() => setSelectedProjectId('p-1')}>pick project</button>
    </div>
  );
}

/**
 * Serves the memberships and an empty project list, then renders the header inside the providers the app uses.
 * @param memberships The body's `tenants` array.
 * @param switchTenant The seam spy; resolves by default.
 * @returns The seam spy, for call assertions.
 */
function renderHeader(memberships: unknown[], switchTenant: (id: string) => Promise<void> = vi.fn(async () => {})) {
  mockServer.use(
    http.get('/api/v1/session/tenants', () => HttpResponse.json({ tenants: memberships })),
    http.get('/api/v1/projects', () => HttpResponse.json([])),
  );
  render(
    <AuthContextTestHarness session={SESSION} names={{ tenantName: 'Dev Tenant', userDisplayName: 'Alice Admin' }} switchTenant={switchTenant}>
      <ClientProvider>
        <TenantProvider>
          <SelectedProjectProvider>
            <MemoryRouter initialEntries={['/runs']}>
              <Routes>
                <Route
                  path="*"
                  element={
                    <>
                      <AppHeader />
                      <Probe />
                    </>
                  }
                />
              </Routes>
            </MemoryRouter>
          </SelectedProjectProvider>
        </TenantProvider>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return switchTenant;
}

describe('header tenant menu', () => {
  it('lists only the caller memberships and marks the current one', async () => {
    const user = userEvent.setup();
    renderHeader([DEV, ACME]);
    await user.click(await screen.findByRole('button', { name: /Switch tenant/ }));
    const items = screen.getAllByRole('menuitemradio');
    expect(items.map((i) => i.textContent)).toEqual(['Dev TenantAdmin (current)', 'Acme CorpViewer']);
    expect(screen.getByRole('menuitemradio', { name: /Dev Tenant/ })).toHaveAttribute('aria-checked', 'true');
    expect(screen.getByRole('menuitemradio', { name: /Acme Corp/ })).toHaveAttribute('aria-checked', 'false');
  });

  it('shows the plain badge and no menu with a single membership', async () => {
    renderHeader([DEV]);
    await waitFor(() => expect(screen.getByText('Dev Tenant')).toBeInTheDocument());
    expect(screen.queryByRole('button', { name: /Switch tenant/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });

  it('switches through the seam, clears the selected project and returns to the Dashboard', async () => {
    const user = userEvent.setup();
    const switchTenant = renderHeader([DEV, ACME]);
    await user.click(screen.getByRole('button', { name: 'pick project' }));
    expect(screen.getByTestId('project')).toHaveTextContent('p-1');
    expect(screen.getByTestId('path')).toHaveTextContent('/runs');

    await user.click(await screen.findByRole('button', { name: /Switch tenant/ }));
    await user.click(screen.getByRole('menuitemradio', { name: /Acme Corp/ }));

    await waitFor(() => expect(screen.getByTestId('path')).toHaveTextContent('/dashboard'));
    expect(switchTenant).toHaveBeenCalledWith(ACME.tenantId);
    expect(screen.getByTestId('project')).toHaveTextContent('none');
  });

  it('keeps the tenant and the project and shows a message when the switch is refused', async () => {
    const user = userEvent.setup();
    renderHeader([DEV, ACME], () => Promise.reject(new Error('refused')));
    await user.click(screen.getByRole('button', { name: 'pick project' }));
    await user.click(await screen.findByRole('button', { name: /Switch tenant/ }));
    await user.click(screen.getByRole('menuitemradio', { name: /Acme Corp/ }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not switch tenant.');
    expect(screen.getByTestId('path')).toHaveTextContent('/runs');
    expect(screen.getByTestId('project')).toHaveTextContent('p-1');
  });
});
