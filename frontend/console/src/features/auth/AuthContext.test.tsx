/**
 * File: AuthContext.test.tsx
 * Proves the real `AuthProvider`: after sign-in it asks `GET /api/v1/session/me` once and exposes the
 * permission codes (loading, then ready; or failed, which fails closed), the display names, and that
 * the session is built from identity claims only (a token `role` claim is ignored).
 */
import { PERMISSIONS } from './permissions';
import { describe, expect, it } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { mockServer } from '@/shared/api/mocks/server';
import { AuthProvider, useAuth } from './AuthContext';
import { useHasPermission } from './permissions';

/**
 * Builds an unsigned JWT-shaped token carrying the given claims (the client never verifies it).
 * @param claims The payload claims.
 * @returns A three-segment token string.
 */
function fakeToken(claims: Record<string, unknown>): string {
  const b64 = (o: unknown) => btoa(JSON.stringify(o)).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
  return `${b64({ alg: 'none' })}.${b64(claims)}.sig`;
}

/** Shows the permission state and two answered codes, with a button that signs in. */
function Probe() {
  const { session, permissions, names, signIn } = useAuth();
  const canStart = useHasPermission(PERMISSIONS.runsStart);
  const canCancel = useHasPermission(PERMISSIONS.runsCancel);
  return (
    <div>
      <output data-testid="status">{permissions.status}</output>
      <output data-testid="start">{String(canStart)}</output>
      <output data-testid="cancel">{String(canCancel)}</output>
      <output data-testid="user">{names.userDisplayName ?? ''}</output>
      <output data-testid="session">{session ? JSON.stringify(Object.keys(session).sort()) : 'none'}</output>
      <button onClick={() => void signIn({ userId: 'u-1', tenantId: 't-1' })}>sign in</button>
    </div>
  );
}

/** Serves a dev token that still carries a stale role claim. */
function serveToken(): void {
  mockServer.use(
    http.post('/api/v1/dev-auth/token', () =>
      HttpResponse.json({ accessToken: fakeToken({ sub: 'u-1', tenant_id: 't-1', role: 'Admin', exp: 4102444800 }), expiresAtUtc: '2099-01-01T00:00:00Z' }),
    ),
  );
}

describe('AuthProvider permissions', () => {
  it('is loading until session/me answers, then holds exactly the returned codes', async () => {
    serveToken();
    let release: () => void = () => {};
    const gate = new Promise<void>((resolve) => (release = resolve));
    mockServer.use(
      http.get('/api/v1/session/me', async () => {
        await gate;
        return HttpResponse.json({ tenantName: 'Acme', userDisplayName: 'Jane', permissionCodes: [PERMISSIONS.runsStart] });
      }),
    );
    render(
      <AuthProvider>
        <Probe />
      </AuthProvider>,
    );
    act(() => screen.getByText('sign in').click());

    await waitFor(() => expect(screen.getByTestId('session')).not.toHaveTextContent('none'));
    expect(screen.getByTestId('status')).toHaveTextContent('loading');
    expect(screen.getByTestId('start')).toHaveTextContent('false');

    release();
    await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));
    expect(screen.getByTestId('start')).toHaveTextContent('true');
    expect(screen.getByTestId('cancel')).toHaveTextContent('false');
    expect(screen.getByTestId('user')).toHaveTextContent('Jane');
  });

  it('fails closed when session/me fails', async () => {
    serveToken();
    mockServer.use(http.get('/api/v1/session/me', () => new HttpResponse(null, { status: 500 })));
    render(
      <AuthProvider>
        <Probe />
      </AuthProvider>,
    );
    act(() => screen.getByText('sign in').click());

    await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('failed'));
    expect(screen.getByTestId('start')).toHaveTextContent('false');
    expect(screen.getByTestId('cancel')).toHaveTextContent('false');
  });

  it('builds the session from identity claims only, ignoring a token role claim', async () => {
    serveToken();
    mockServer.use(http.get('/api/v1/session/me', () => HttpResponse.json({ tenantName: null, userDisplayName: null, permissionCodes: [] })));
    render(
      <AuthProvider>
        <Probe />
      </AuthProvider>,
    );
    act(() => screen.getByText('sign in').click());

    await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));
    expect(screen.getByTestId('session')).toHaveTextContent('["expiresAtUtc","tenantId","userId"]');
    expect(screen.getByTestId('start')).toHaveTextContent('false');
  });
});

/** Shows the acting tenant and permission codes, with a sign-in button and a switch button. */
function SwitchProbe() {
  const { session, permissions, signIn, switchTenant } = useAuth();
  return (
    <div>
      <output data-testid="tenant">{session?.tenantId ?? 'none'}</output>
      <output data-testid="codes">{permissions.status === 'ready' ? permissions.codes.join(',') : permissions.status}</output>
      <button onClick={() => void signIn({ userId: 'u-1', tenantId: 't-1' })}>sign in</button>
      <button onClick={() => void switchTenant('t-2').catch(() => {})}>switch</button>
    </div>
  );
}

describe('AuthProvider switchTenant seam', () => {
  it('installs the new token, tenant and permissions, sending the old bearer token', async () => {
    serveToken();
    let seenAuth: string | null = null;
    mockServer.use(
      http.post('/api/v1/dev-auth/switch-tenant', ({ request }) => {
        seenAuth = request.headers.get('authorization');
        return HttpResponse.json({ accessToken: fakeToken({ sub: 'u-1', tenant_id: 't-2', exp: 4102444800 }), expiresAtUtc: '2099-01-01T00:00:00Z' });
      }),
      http.get('/api/v1/session/me', ({ request }) =>
        HttpResponse.json({
          tenantName: 'x',
          userDisplayName: 'y',
          permissionCodes: request.headers.get('authorization')?.endsWith('sig') && seenAuth ? [PERMISSIONS.runsStart] : [],
        }),
      ),
    );
    render(
      <AuthProvider>
        <SwitchProbe />
      </AuthProvider>,
    );
    act(() => screen.getByText('sign in').click());
    await waitFor(() => expect(screen.getByTestId('tenant')).toHaveTextContent('t-1'));
    await waitFor(() => expect(screen.getByTestId('codes')).not.toHaveTextContent('loading'));
    expect(screen.getByTestId('codes')).toBeEmptyDOMElement();

    act(() => screen.getByText('switch').click());
    await waitFor(() => expect(screen.getByTestId('tenant')).toHaveTextContent('t-2'));
    expect(seenAuth).toMatch(/^Bearer /);
    await waitFor(() => expect(screen.getByTestId('codes')).toHaveTextContent(PERMISSIONS.runsStart));
  });

  it('leaves the session unchanged when the server refuses the switch', async () => {
    serveToken();
    mockServer.use(
      http.post('/api/v1/dev-auth/switch-tenant', () => new HttpResponse(null, { status: 404 })),
      http.get('/api/v1/session/me', () => HttpResponse.json({ tenantName: 'x', userDisplayName: 'y', permissionCodes: [] })),
    );
    render(
      <AuthProvider>
        <SwitchProbe />
      </AuthProvider>,
    );
    act(() => screen.getByText('sign in').click());
    await waitFor(() => expect(screen.getByTestId('tenant')).toHaveTextContent('t-1'));
    act(() => screen.getByText('switch').click());
    await new Promise((r) => setTimeout(r, 50));
    expect(screen.getByTestId('tenant')).toHaveTextContent('t-1');
  });
});
