/**
 * File: queueLinks.ts
 * Builds the links into the Queues tab of Runs (`/runs?tab=queues`), the one place that tab's URL shape is written.
 * Queues left the left nav (build-console-nav-consolidation), so a project's Queues tab, the Projects page's "Shared"
 * entry and the old `/queues` redirect all point here. The project scope is the usual `projectId` query parameter;
 * tenant-wide queues (no project) use `shared=1`, because there is no project id to put in the URL.
 */
import { PROJECT_SCOPE_PARAM } from './useProjectScope';

/** The URL query parameter that narrows the Queues tab to tenant-wide queues (no project). */
export const SHARED_SCOPE_PARAM = 'shared';

/** The Projects-page path of the "Shared" entry (tenant-wide assets and queues). It is a static route ahead of `/projects/:projectId`. */
export const SHARED_PROJECTS_PATH = '/projects/shared';

/**
 * Builds the link to the Queues tab for one scope.
 * @param scope A project id, `'shared'` for tenant-wide queues, or null/absent for "All projects".
 * @returns The `/runs?tab=queues` URL with that scope.
 * @remarks
 * Steps:
 * 1. Always select the Queues tab.
 * 2. `'shared'` adds `shared=1`; a project id adds `projectId=<id>`; null adds nothing (All projects).
 */
export function queuesTabLink(scope?: string | null): string {
  const params = new URLSearchParams({ tab: 'queues' });
  if (scope === 'shared') params.set(SHARED_SCOPE_PARAM, '1');
  else if (scope) params.set(PROJECT_SCOPE_PARAM, scope);
  return `/runs?${params.toString()}`;
}
