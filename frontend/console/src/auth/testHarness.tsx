/**
 * File: testHarness.tsx
 * Test-only helper that supplies a pre-built `Session` to `AuthContext` without calling the real
 * dev-auth network endpoint -- used by `RouteGuard.test.tsx` and any other test that needs a
 * signed-in session as a precondition rather than as the thing under test.
 */
import type { ReactNode } from 'react';
import { AuthContext, type Session } from './AuthContext';

/** Provides a fixed, pre-built session to its subtree for tests. */
export function AuthContextTestHarness({ session, children }: { session: Session | null; children: ReactNode }) {
  return (
    <AuthContext.Provider value={{ session, signIn: async () => {}, signOut: () => {} }}>
      {children}
    </AuthContext.Provider>
  );
}
