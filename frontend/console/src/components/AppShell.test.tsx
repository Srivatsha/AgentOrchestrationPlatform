/**
 * File: AppShell.test.tsx
 * Proves the real bug report this fixes stays fixed: the sidebar user label and the header tenant
 * badge render a human-readable name from `GET /api/v1/session/me` (mocked via MSW, the same
 * "real client, mocked network" style `HttpWorkflowRunReadClient.test.ts` uses) instead of the raw
 * `session.userId`/`tenantId` GUIDs -- and that a failed/slow lookup falls back to those raw ids
 * rather than a blank or crashed shell.
 */
import { describe, expect, it } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { mockServer } from '../api/mocks/server';
import { AppShell } from './AppShell';
import { AuthContextTestHarness } from '../auth/testHarness';
import { TenantProvider } from '../auth/TenantContext';
import { SelectedProjectProvider } from '../projects/ProjectContext';
import { ClientProvider } from '../clients/ClientProvider';

const SESSION = {
  userId: '11111111-1111-1111-1111-111111111111',
  tenantId: '22222222-2222-2222-2222-222222222222',
  // Admin sees every nav link; who sees Approvals is covered in navVisibility.test.ts.
  role: 'Admin' as const,
  expiresAtUtc: new Date('2099-01-01T00:00:00Z'),
};

/** Renders the shell inside a router and auth provider, as the app does. */
function renderShell() {
  return render(
    <AuthContextTestHarness session={SESSION}>
      {/* ClientProvider/SelectedProjectProvider are needed only because AppShell's header always
          renders ProjectDropdown (router.tsx wraps AppShell the identical way) -- its own
          useProjects()/useSelectedProject() calls would otherwise throw outside their providers.
          Neither is overridden with a fake: ProjectDropdown renders nothing on "/dashboard"
          (outside ROUTES_WHERE_RELEVANT) regardless of what its own network call returns. */}
      <ClientProvider>
        <TenantProvider>
          <SelectedProjectProvider>
            <MemoryRouter initialEntries={['/dashboard']}>
              <Routes>
                <Route path="/" element={<AppShell />}>
                  <Route path="dashboard" element={<div>Dashboard content</div>} />
                </Route>
              </Routes>
            </MemoryRouter>
          </SelectedProjectProvider>
        </TenantProvider>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('AppShell', () => {
  it('renders the raw userId/tenantId as a fallback before the session profile lookup resolves', () => {
    // No mockServer.use() override here -- the request is left genuinely unhandled (bypassed to a
    // real fetch that fails in this test environment), proving the chrome never goes blank while
    // waiting, nor crashes: it shows exactly what it showed before GET /api/v1/session/me existed.
    renderShell();

    expect(screen.getByText(SESSION.userId)).toBeInTheDocument();
    expect(screen.getByText(SESSION.tenantId)).toBeInTheDocument();
  });

  it('replaces the raw userId/tenantId with the real resolved names once GET /api/v1/session/me succeeds', async () => {
    mockServer.use(
      http.get('/api/v1/session/me', () =>
        HttpResponse.json({ tenantName: 'Acme Corp', userDisplayName: 'Jane Operator' }),
      ),
    );

    renderShell();

    await waitFor(() => expect(screen.getByText('Jane Operator')).toBeInTheDocument());
    expect(screen.getByText('Acme Corp')).toBeInTheDocument();
    expect(screen.queryByText(SESSION.userId)).not.toBeInTheDocument();
    expect(screen.queryByText(SESSION.tenantId)).not.toBeInTheDocument();
  });

  it('falls back to the raw userId/tenantId (not a blank chrome) when GET /api/v1/session/me fails', async () => {
    mockServer.use(http.get('/api/v1/session/me', () => new HttpResponse(null, { status: 500 })));

    renderShell();

    // The failure resolves asynchronously (apiFetch's rejected promise); assert the fallback is
    // still present after letting that rejection settle, never a thrown error or blank label.
    await waitFor(() => expect(screen.getByText(SESSION.userId)).toBeInTheDocument());
    expect(screen.getByText(SESSION.tenantId)).toBeInTheDocument();
  });

  it('renders the grouped nav from the one nav definition, in the owner-decided order', () => {
    renderShell();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    const groups = Array.from(nav.querySelectorAll('div.uppercase')).map((el) => el.textContent);
    expect(groups).toEqual(['Overview', 'Build', 'Release', 'Execution', 'Configure']);
    const links = Array.from(nav.querySelectorAll('a')).map((el) => el.textContent);
    expect(links).toEqual(['Dashboard', 'Workflow Studio', 'Environments', 'Runs', 'Approvals', 'Queues', 'Projects', 'Assets', 'Personas']);
    expect(screen.getByRole('link', { name: 'Runs' })).toHaveAttribute('href', '/runs');
  });
});
