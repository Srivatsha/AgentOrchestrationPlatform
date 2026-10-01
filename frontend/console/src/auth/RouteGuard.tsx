/**
 * File: RouteGuard.tsx
 * UX-only RBAC route guarding. This is advisory: it exists so a Viewer never even sees an
 * "Approve" route render, but it is never the actual authority -- every write call the resolved
 * page makes (approve/reject, start a run) is re-checked server-side by the gateway's own named
 * authorization policies (`CanStartRun`/`CanReadRun`/`CanResolveApproval`), which is what a
 * tampered client or a stale role claim is actually stopped by. If this guard and the server
 * ever disagree, the server wins and the UI shows whatever error it returns.
 */
import type { ReactNode } from 'react';
import { Navigate } from 'react-router-dom';
import { useAuth, type Session } from './AuthContext';

/** Roles allowed through a guarded route. */
export type AllowedRole = Session['role'];

/**
 * Renders `children` only if the signed-in session's role is in `roles`; otherwise redirects.
 * @param roles The roles permitted to view this route.
 * @param children The route content to render when permitted.
 */
export function RouteGuard({ roles, children }: { roles: AllowedRole[]; children: ReactNode }) {
  const { session } = useAuth();

  if (!session) {
    return <Navigate to="/login" replace />;
  }

  if (!roles.includes(session.role) && session.role !== 'Admin') {
    return <Navigate to="/forbidden" replace />;
  }

  return <>{children}</>;
}
