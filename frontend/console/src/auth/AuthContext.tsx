/**
 * File: AuthContext.tsx
 * Session state for the whole app: who is signed in, under which tenant, with which role. This
 * is the ONE place a token is requested and decoded; every other part of the app (including
 * `TenantContext`) reads from this context rather than re-deriving anything from a token itself.
 *
 * This environment has no real IdP yet (see `DevTokenIssuer.cs`'s own file header on the gateway
 * side) so "signing in" here means asking the gateway's dev-only token issuer for a token, which
 * only works because that issuer performs no real credential check -- this is a deliberate,
 * clearly-labelled stand-in for a real login screen, not a production auth flow.
 */
import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from 'react';
import { issueDevToken } from '../api/devAuthClient';
import { decodeJwtPayload } from './jwt';
import { clearToken, setToken } from './tokenStore';
import type { DevTokenRequest } from '../api/types';

/** The authenticated session's identity, decoded once from the token at sign-in. */
export interface Session {
  userId: string;
  tenantId: string;
  role: 'Operator' | 'Viewer' | 'Approver' | 'Admin';
  expiresAtUtc: Date;
}

/** The shape `AuthContext` provides to the component tree. */
export interface AuthContextValue {
  session: Session | null;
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

  const signIn = useCallback(async (request: DevTokenRequest) => {
    const response = await issueDevToken(request);
    setToken(response.accessToken);
    const claims = decodeJwtPayload(response.accessToken);
    setSession({
      userId: claims.sub,
      tenantId: claims.tenant_id,
      role: claims.role as Session['role'],
      expiresAtUtc: new Date(response.expiresAtUtc),
    });
  }, []);

  const signOut = useCallback(() => {
    clearToken();
    setSession(null);
  }, []);

  const value = useMemo(() => ({ session, signIn, signOut }), [session, signIn, signOut]);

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
