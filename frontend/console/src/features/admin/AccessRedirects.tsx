/**
 * File: AccessRedirects.tsx
 * Added 2026-12-02 (build-access-page). The old Users, Personas and help links keep working after those pages merged into Access:
 *  - `/users` goes to `/access?tab=people`;
 *  - `/personas` goes to `/access?tab=people`, `/personas?tab=permissions` to `/access?tab=roles`, `/personas?tab=approvals` to `/access?tab=approvals`;
 *  - `/help/personas` and `/help/users` go to `/help/access` (a `#section` on the old link is kept).
 * Presentational redirects only; no data and no permission change.
 */
import { Navigate, useLocation, useSearchParams } from 'react-router-dom';

/**
 * Works out the Access tab an old link meant.
 * @param legacyTab The old `?tab=` value from `/personas` (or null).
 * @returns `roles` for `permissions`, `approvals` for `approvals`, otherwise `people`.
 */
export function accessTabForLegacy(legacyTab: string | null): 'people' | 'roles' | 'approvals' {
  if (legacyTab === 'permissions') return 'roles';
  if (legacyTab === 'approvals') return 'approvals';
  return 'people';
}

/**
 * Redirect for `/users` and `/personas`.
 * @returns A replace-navigation to `/access?tab=...`.
 * @remarks
 * Steps:
 * 1. Read the old `?tab=` (only `/personas` had one).
 * 2. Map it with {@link accessTabForLegacy} and replace the history entry so Back does not bounce.
 */
export function AccessRedirect() {
  const [params] = useSearchParams();
  return <Navigate to={`/access?tab=${accessTabForLegacy(params.get('tab'))}`} replace />;
}

/**
 * Redirect for `/help/personas` and `/help/users` to the merged Access help page.
 * @returns A replace-navigation to `/help/access`, keeping any `#section`.
 */
export function AccessHelpRedirect() {
  const { hash } = useLocation();
  return <Navigate to={`/help/access${hash}`} replace />;
}
