/**
 * File: testHarness.tsx
 * Test-only helper that supplies a pre-built `Session` to `AuthContext` without calling the real
 * dev-auth network endpoint -- used by `RouteGuard.test.tsx` and any other test that needs a
 * signed-in session as a precondition rather than as the thing under test.
 */
import type { ReactNode } from 'react';
import { ACTION_PERMISSIONS, type ConsoleAction } from './permissionMatrix';
import { PERMISSIONS } from './permissions';
import { AuthContext, type PermissionState, type Session, type SessionNames } from './AuthContext';

/**
 * The permission codes that allow the given Console actions, looked up in the matrix, so a test names
 * actions and never a code string.
 * @param actions The actions the signed-in test user may perform.
 * @returns The codes to pass as `permissions` to `AuthContextTestHarness`.
 */
export function codesFor(...actions: ConsoleAction[]): string[] {
  return actions.map((a) => ACTION_PERMISSIONS[a]);
}

/** Every permission code the UI knows, for tests that need an all-powerful user. */
export const ALL_CODES: readonly string[] = Object.values(PERMISSIONS);

/**
 * Provides a fixed, pre-built session to its subtree for tests.
 * @param session The session, or null for signed out.
 * @param permissions The permission codes held (ready state), or an explicit state for loading/failed cases; defaults to none.
 * @param names The resolved display names, or nulls (the default) as while loading.
 * @param switchTenant Optional stand-in for the tenant-switch seam; defaults to a no-op.
 * @param children The subtree.
 */
export function AuthContextTestHarness({
  session,
  permissions = [],
  names = { tenantName: null, userDisplayName: null },
  switchTenant = async () => {},
  children,
}: {
  session: Session | null;
  permissions?: readonly string[] | PermissionState;
  names?: SessionNames;
  switchTenant?: (tenantId: string) => Promise<void>;
  children: ReactNode;
}) {
  const state: PermissionState = Array.isArray(permissions) ? { status: 'ready', codes: permissions } : (permissions as PermissionState);
  return (
    <AuthContext.Provider
      value={{ session, permissions: state, names, signIn: async () => {}, signOut: () => {}, switchTenant }}
    >
      {children}
    </AuthContext.Provider>
  );
}
