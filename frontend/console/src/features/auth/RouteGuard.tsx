/**
 * File: RouteGuard.tsx
 * UX-only permission route guarding. This is advisory: it exists so a user never sees a route they
 * cannot use render, but it is never the actual authority -- every call the page makes is
 * re-checked server-side against the caller's database personas. If this guard and the server ever
 * disagree, the server wins and the UI shows whatever error it returns.
 *
 * The answer comes from the permission codes `GET /api/v1/session/me` returns (see `permissions.ts`).
 * While they load the guard shows a neutral loading state (never a "forbidden" flash); if the lookup
 * failed it fails closed with a clear message instead of rendering the page or crashing.
 * Updated 2026-11-25 (starter agents 2): `anyOf` lets a route open for a holder of any one of several permissions.
 */
import type { ReactNode } from 'react';
import { Navigate } from 'react-router-dom';
import { useAuth } from './AuthContext';
import { useAnyPermissionAnswer } from './permissions';

/**
 * Renders `children` only if the signed-in user holds `permission` (or no permission is required).
 * @param permission The permission code the route needs, or omitted when any signed-in user may enter
 * (reads that the server leaves open; their write buttons gate themselves).
 * @param anyOf Alternative to `permission`: the user may enter holding at least one of these codes (the page gates its write actions itself).
 * @param children The route content to render when permitted.
 * @remarks
 * Steps:
 * 1. No session: redirect to sign-in.
 * 2. No permission required: render the children.
 * 3. Codes still loading: show a loading status, not forbidden and not the page.
 * 4. Lookup failed: show a fail-closed message.
 * 5. Code not held: redirect to /forbidden; held: render the children.
 */
export function RouteGuard({ permission, anyOf, children }: { permission?: string; anyOf?: readonly string[]; children: ReactNode }) {
  const { session } = useAuth();
  const required = anyOf ?? (permission ? [permission] : []);
  const answer = useAnyPermissionAnswer(required);

  if (!session) {
    return <Navigate to="/login" replace />;
  }
  if (required.length === 0) {
    return <>{children}</>;
  }
  if (answer === 'loading') {
    return (
      <p className="text-sm text-ink-soft" role="status" data-testid="guard-loading">
        Checking your access…
      </p>
    );
  }
  if (answer === 'failed') {
    return (
      <p className="text-sm text-danger" role="alert" data-testid="guard-failed">
        Could not verify your permissions, so this page is hidden. Reload, or sign in again.
      </p>
    );
  }
  if (answer === 'denied') {
    return <Navigate to="/forbidden" replace />;
  }
  return <>{children}</>;
}
