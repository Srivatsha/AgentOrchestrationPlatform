/**
 * File: LoginPage.test.tsx
 * Proves the dev sign-in by name: users are listed by display name and email, the tenant picker offers
 * that user's tenants by name, the ids are posted to the token endpoint, and no GUID appears anywhere
 * on the page (text, option values, placeholders). The page stays labelled dev-only.
 */
import { afterEach, describe, expect, it } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { mockServer } from '../api/mocks/server';
import { AuthProvider } from '../auth/AuthContext';
import { clearToken } from '../auth/tokenStore';
import { LoginPage } from './LoginPage';

const GUID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;
const DEV_ID = '11111111-1111-1111-1111-111111111111';
const ACME_ID = '22222222-2222-2222-2222-222222222222';
const ALICE = '33333333-3333-3333-3333-333333333333';

/**
 * Builds an unsigned JWT-shaped token carrying the given claims.
 * @param claims The payload claims.
 * @returns A three-segment token string.
 */
function fakeToken(claims: Record<string, unknown>): string {
  const b64 = (o: unknown) => btoa(JSON.stringify(o)).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
  return `${b64({ alg: 'none' })}.${b64(claims)}.sig`;
}

/**
 * Serves the dev user list and captures the body posted to the token endpoint.
 * @param posted Receives the posted JSON body.
 */
function serve(posted: { body?: unknown }): void {
  mockServer.use(
    http.get('/api/v1/dev-auth/users', () =>
      HttpResponse.json({
        users: [
          {
            userId: ALICE,
            displayName: 'Alice Admin',
            email: 'alice@example.test',
            tenants: [
              { tenantId: DEV_ID, tenantName: 'Dev Tenant' },
              { tenantId: ACME_ID, tenantName: 'Acme Corp' },
            ],
          },
          {
            userId: '44444444-4444-4444-4444-444444444444',
            displayName: 'Victor Viewer',
            email: 'victor@example.test',
            tenants: [{ tenantId: DEV_ID, tenantName: 'Dev Tenant' }],
          },
        ],
      }),
    ),
    http.post('/api/v1/dev-auth/token', async ({ request }) => {
      posted.body = await request.json();
      return HttpResponse.json({
        accessToken: fakeToken({ sub: ALICE, tenant_id: ACME_ID, exp: 4102444800 }),
        expiresAtUtc: '2099-01-01T00:00:00Z',
      });
    }),
    http.get('/api/v1/session/me', () => HttpResponse.json({ tenantName: 'Acme Corp', userDisplayName: 'Alice Admin', permissionCodes: [] })),
  );
}

/** Renders the page with a router that exposes where sign-in navigates to. */
function renderPage() {
  render(
    <AuthProvider>
      <MemoryRouter initialEntries={['/login']}>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/dashboard" element={<div>Dashboard reached</div>} />
        </Routes>
      </MemoryRouter>
    </AuthProvider>,
  );
}

afterEach(() => clearToken());

describe('LoginPage (dev sign-in by name)', () => {
  it('picks a user by name and email, then a tenant by name, and posts the ids without showing them', async () => {
    const posted: { body?: unknown } = {};
    serve(posted);
    const user = userEvent.setup();
    renderPage();

    expect(screen.getByText(/Dev-only sign-in/)).toBeInTheDocument();
    await screen.findByRole('option', { name: 'Alice Admin (alice@example.test)' });
    await user.selectOptions(screen.getByLabelText('User'), 'Alice Admin (alice@example.test)');
    const tenants = screen.getByLabelText('Tenant');
    expect(Array.from(tenants.querySelectorAll('option')).map((o) => o.textContent)).toEqual(['Choose a tenant', 'Dev Tenant', 'Acme Corp']);
    await user.selectOptions(tenants, 'Acme Corp');

    // No GUID in any text, value or placeholder on the page.
    expect(document.body.innerHTML).not.toMatch(GUID);

    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    await screen.findByText('Dashboard reached');
    expect(posted.body).toEqual({ userId: ALICE, tenantId: ACME_ID });
  });

  it('preselects the only tenant of a single-tenant user and keeps Sign in disabled until both are chosen', async () => {
    serve({});
    const user = userEvent.setup();
    renderPage();
    const button = screen.getByRole('button', { name: 'Sign in' });
    expect(button).toBeDisabled();
    await screen.findByRole('option', { name: /Victor Viewer/ });
    await user.selectOptions(screen.getByLabelText('User'), 'Victor Viewer (victor@example.test)');
    await waitFor(() => expect(screen.getByLabelText('Tenant')).toHaveDisplayValue('Dev Tenant'));
    expect(button).toBeEnabled();
  });

  it('says so when the dev endpoints are off', async () => {
    mockServer.use(http.get('/api/v1/dev-auth/users', () => new HttpResponse(null, { status: 404 })));
    renderPage();
    expect(await screen.findByRole('alert')).toHaveTextContent('not available in this environment');
  });
});
