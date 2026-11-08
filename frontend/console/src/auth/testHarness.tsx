/**
 * File: testHarness.tsx
 * Test-only helper that supplies a pre-built `Session` to `AuthContext` without calling the real
 * dev-auth network endpoint -- used by `RouteGuard.test.tsx` and any other test that needs a
 * signed-in session as a precondition rather than as the thing under test.
 */
import type { ReactNode } from 'react';
import { AuthContext, type PermissionState, type Session, type SessionNames } from './AuthContext';

/**
 * Provides a fixed, pre-built session to its subtree for tests.
 * @param session The session, or null for signed out.
 * @param permissions The permission codes held (ready state), or an explicit state for loading/failed cases; defaults to none.
 * @param names The resolved display names, or nulls (the default) as while loading.
 * @param children The subtree.
 */
export function AuthContextTestHarness({
  session,
  permissions = [],
  names = { tenantName: null, userDisplayName: null },
  children,
}: {
  session: Session | null;
  permissions?: readonly string[] | PermissionState;
  names?: SessionNames;
  children: ReactNode;
}) {
  const state: PermissionState = Array.isArray(permissions) ? { status: 'ready', codes: permissions } : (permissions as PermissionState);
  return (
    <AuthContext.Provider
      value={{ session, permissions: state, names, signIn: async () => {}, signOut: () => {} }}
    >
      {children}
    </AuthContext.Provider>
  );
}
