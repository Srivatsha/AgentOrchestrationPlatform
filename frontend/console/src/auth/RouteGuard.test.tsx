/**
 * File: RouteGuard.test.tsx
 * Proves the UX-only permission guard: signed-out goes to login, a missing code goes to /forbidden,
 * a held code renders the page, loading shows a neutral state (never a forbidden flash), a failed
 * lookup fails closed with a message, and a route with no required code only needs a session. The
 * guard is advisory; the server is the real authority.
 */
import { PERMISSIONS } from './permissions';
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { RouteGuard } from './RouteGuard';
import { AuthContextTestHarness } from './testHarness';
import type { PermissionState } from './AuthContext';

const SESSION = { userId: 'u1', tenantId: 't1', expiresAtUtc: new Date() };

/**
 * Renders a guarded /approvals route under the given auth state.
 * @param session The session, or null for signed out.
 * @param permissions The codes held, or an explicit loading/failed state.
 * @param permission The code the route needs, or null for a route that needs only a session.
 */
function renderGuard(session: typeof SESSION | null, permissions: readonly string[] | PermissionState, permission: string | null = PERMISSIONS.approvalsResolve) {
  return render(
    <AuthContextTestHarness session={session} permissions={permissions}>
      <MemoryRouter initialEntries={['/approvals']}>
        <Routes>
          <Route path="/login" element={<div>Login page</div>} />
          <Route path="/forbidden" element={<div>Forbidden page</div>} />
          <Route
            path="/approvals"
            element={
              <RouteGuard permission={permission ?? undefined}>
                <div>Approvals page</div>
              </RouteGuard>
            }
          />
        </Routes>
      </MemoryRouter>
    </AuthContextTestHarness>,
  );
}

describe('RouteGuard', () => {
  it('redirects to /login when no session exists', () => {
    renderGuard(null, []);
    expect(screen.getByText('Login page')).toBeInTheDocument();
  });

  it('redirects to /forbidden when the permission is not held', () => {
    renderGuard(SESSION, [PERMISSIONS.runsView]);
    expect(screen.getByText('Forbidden page')).toBeInTheDocument();
  });

  it('renders children when the permission is held', () => {
    renderGuard(SESSION, [PERMISSIONS.approvalsResolve]);
    expect(screen.getByText('Approvals page')).toBeInTheDocument();
  });

  it('shows a loading state, neither the page nor forbidden, while permissions load', () => {
    renderGuard(SESSION, { status: 'loading' });
    expect(screen.getByTestId('guard-loading')).toBeInTheDocument();
    expect(screen.queryByText('Forbidden page')).not.toBeInTheDocument();
    expect(screen.queryByText('Approvals page')).not.toBeInTheDocument();
  });

  it('fails closed with a clear message when the permission lookup failed', () => {
    renderGuard(SESSION, { status: 'failed' });
    expect(screen.getByTestId('guard-failed')).toHaveTextContent('Could not verify your permissions');
    expect(screen.queryByText('Approvals page')).not.toBeInTheDocument();
  });

  it('lets any signed-in user into a route that needs no code, even while permissions load', () => {
    renderGuard(SESSION, { status: 'loading' }, null);
    expect(screen.getByText('Approvals page')).toBeInTheDocument();
  });
});
