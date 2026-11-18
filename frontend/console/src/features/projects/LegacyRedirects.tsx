/**
 * File: LegacyRedirects.tsx
 * The old `/queues` and `/assets` routes (build-console-nav-consolidation). Both pages left the left nav, so a bookmark, a help link
 * or an old e2e path must still land somewhere useful, with the project scope kept. These are the only two redirect components.
 */
import { Navigate, useLocation } from 'react-router-dom';
import { PROJECT_SCOPE_PARAM } from './useProjectScope';
import { SHARED_PROJECTS_PATH } from './queueLinks';

/**
 * `/queues[?...]` goes to `/runs?tab=queues` with every query parameter kept (so `?projectId=` and `?shared=1` survive).
 * @returns A replace-navigation to the Queues tab of Runs.
 * @remarks
 * Steps:
 * 1. Copy the incoming query string.
 * 2. Force `tab=queues`.
 * 3. Replace the history entry, so Back does not return to the dead route.
 */
export function QueuesRedirect() {
  const { search } = useLocation();
  const params = new URLSearchParams(search);
  params.set('tab', 'queues');
  return <Navigate to={`/runs?${params.toString()}`} replace />;
}

/**
 * `/assets[?...]` goes to the selected project's Assets tab, or to the Shared entry for "All projects".
 * @returns A replace-navigation to Projects.
 * @remarks
 * Steps:
 * 1. Read `?projectId=` from the incoming query string.
 * 2. With a project, go to `/projects/<id>?tab=assets`.
 * 3. Without one ("All projects"), go to the Shared entry, which shows tenant-wide assets.
 */
export function AssetsRedirect() {
  const { search } = useLocation();
  const projectId = new URLSearchParams(search).get(PROJECT_SCOPE_PARAM);
  const to = projectId ? `/projects/${encodeURIComponent(projectId)}?tab=assets` : `${SHARED_PROJECTS_PATH}?tab=assets`;
  return <Navigate to={to} replace />;
}
