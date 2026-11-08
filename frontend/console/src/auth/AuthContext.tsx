/**
 * File: AuthContext.tsx
 * Session state for the whole app: who is signed in, under which tenant, and what they may do (permission codes from `GET /api/v1/session/me`, never a token claim). This
 * is the ONE place a token is requested and decoded; every other part of the app (including
 * `TenantContext`) reads from this context rather than re-deriving anything from a token itself.
 *
 * This environment has no real IdP yet (see `DevTokenIssuer.cs`'s own file header on the gateway
 * side) so "signing in" here means asking the gateway's dev-only token issuer for a token, which
 * only works because that issuer performs no real credential check -- this is a deliberate,
 * clearly-labelled stand-in for a real login screen, not a production auth flow.
 */
import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { issueDevToken } from '../api/devAuthClient';
import { getSessionProfile } from '../api/sessionClient';
import { decodeJwtPayload } from './jwt';
import { clearToken, setToken } from './tokenStore';
import type { DevTokenRequest } from '../api/types';

/** The authenticated session's identity, decoded once from the token at sign-in. */
export interface Session {
  userId: string;
  tenantId: string;
  expiresAtUtc: Date;
}

/** What the session's permission lookup knows: still loading, the codes held, or a failed lookup (fail closed). */
export type PermissionState = { status: 'loading' } | { status: 'ready'; codes: readonly string[] } | { status: 'failed' };

/** Human-readable names for the shell chrome, from the same `session/me` call; null parts mean unresolved. */
export interface SessionNames {
  tenantName: string | null;
  userDisplayName: string | null;
}

/** The shape `AuthContext` provides to the component tree. */
export interface AuthContextValue {
  session: Session | null;
  /** The caller's permission codes from `session/me`; `loading` until the call settles. */
  permissions: PermissionState;
  /** The caller's display names from the same call, or nulls while loading or after a failure. */
  names: SessionNames;
  signIn(request: DevTokenRequest): Promise<void>;
  signOut(): void;
}

/** Exported (only) so `src/auth/testHarness.tsx` can supply a pre-built session without going
 * through a real `signIn()` network call in a test -- no production code outside this file
 * reaches for this directly; every real consumer goes through `useAuth()` below. */
export const AuthContext = createContext<AuthContextValue | null>(null);

/**
 * Provides session state to the app. Must wrap everything that needs to know "who is signed in"
 * -- the router's route guards, `TenantProvider`, and every page.
 * @param children The app tree this session applies to.
 */
export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(null);
  const [permissions, setPermissions] = useState<PermissionState>({ status: 'loading' });
  const [names, setNames] = useState<SessionNames>({ tenantName: null, userDisplayName: null });

  // One `session/me` call per signed-in user feeds both the permission codes and the display names.
  useEffect(() => {
    if (!session) {
      setPermissions({ status: 'loading' });
      setNames({ tenantName: null, userDisplayName: null });
      return;
    }
    let cancelled = false;
    setPermissions({ status: 'loading' });
    getSessionProfile()
      .then((profile) => {
        if (cancelled) return;
        setNames({ tenantName: profile.tenantName, userDisplayName: profile.userDisplayName });
        setPermissions({ status: 'ready', codes: profile.permissionCodes });
      })
      .catch(() => {
        // Fail closed: no codes means no action is offered; the raw ids stay in the chrome.
        if (cancelled) return;
        setNames({ tenantName: null, userDisplayName: null });
        setPermissions({ status: 'failed' });
      });
    return () => {
      cancelled = true;
    };
  }, [session?.userId, session?.tenantId]);

  const signIn = useCallback(async (request: DevTokenRequest) => {
    const response = await issueDevToken(request);
    setToken(response.accessToken);
    const claims = decodeJwtPayload(response.accessToken);
    setSession({
      userId: claims.sub,
      tenantId: claims.tenant_id,
      expiresAtUtc: new Date(response.expiresAtUtc),
    });
  }, []);

  const signOut = useCallback(() => {
    clearToken();
    setSession(null);
  }, []);

  const value = useMemo(() => ({ session, permissions, names, signIn, signOut }), [session, permissions, names, signIn, signOut]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

/** Reads the current session and sign-in/sign-out actions. Must be called under `AuthProvider`. */
export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used within an AuthProvider.');
  }
  return ctx;
}
