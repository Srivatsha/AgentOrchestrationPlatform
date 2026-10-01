/**
 * File: RouteGuard.test.tsx
 * Proves the UX-only RBAC guard redirects a role that isn't permitted, and that it is explicit
 * this is advisory (the component's own header says the server is the real authority -- this
 * test only covers the client-side redirect behavior, nothing more).
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { RouteGuard } from './RouteGuard';
import { AuthContextTestHarness } from './testHarness';

describe('RouteGuard', () => {
  it('redirects to /login when no session exists', () => {
    render(
      <AuthContextTestHarness session={null}>
        <MemoryRouter initialEntries={['/approvals']}>
          <Routes>
            <Route path="/login" element={<div>Login page</div>} />
            <Route
              path="/approvals"
              element={
                <RouteGuard roles={['Approver']}>
                  <div>Approvals page</div>
                </RouteGuard>
              }
            />
          </Routes>
        </MemoryRouter>
      </AuthContextTestHarness>,
    );
    expect(screen.getByText('Login page')).toBeInTheDocument();
  });

  it('redirects to /forbidden when the session role is not permitted', () => {
    render(
      <AuthContextTestHarness session={{ userId: 'u1', tenantId: 't1', role: 'Viewer', expiresAtUtc: new Date() }}>
        <MemoryRouter initialEntries={['/approvals']}>
          <Routes>
            <Route path="/forbidden" element={<div>Forbidden page</div>} />
            <Route
              path="/approvals"
              element={
                <RouteGuard roles={['Approver']}>
                  <div>Approvals page</div>
                </RouteGuard>
              }
            />
          </Routes>
        </MemoryRouter>
      </AuthContextTestHarness>,
    );
    expect(screen.getByText('Forbidden page')).toBeInTheDocument();
  });

  it('renders children when the session role is permitted', () => {
    render(
      <AuthContextTestHarness session={{ userId: 'u1', tenantId: 't1', role: 'Approver', expiresAtUtc: new Date() }}>
        <MemoryRouter initialEntries={['/approvals']}>
          <Routes>
            <Route
              path="/approvals"
              element={
                <RouteGuard roles={['Approver']}>
                  <div>Approvals page</div>
                </RouteGuard>
              }
            />
          </Routes>
        </MemoryRouter>
      </AuthContextTestHarness>,
    );
    expect(screen.getByText('Approvals page')).toBeInTheDocument();
  });
});
