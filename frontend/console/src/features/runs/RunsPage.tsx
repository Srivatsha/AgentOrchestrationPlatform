/**
 * File: RunsPage.tsx
 * The Execution > Runs page (build-console-nav-consolidation): the shared `Tabs` strip "Runs | Queues", the selection held in the
 * URL (`?tab=runs|queues`, `runs` the default). The Runs tab is the existing run list and the Queues tab is the existing Queues
 * page, both unchanged in behaviour; Queues left the left nav and live here. The project scope (`?projectId=`, or none for
 * "All projects") is shared by both tabs and survives a tab switch because the tab strip keeps every other parameter.
 * Updated 2026-11-25 (polish part 3): the strip is rendered inside the header band of the active tab's page (through `PageHeaderTabsProvider`), not above it.
 * `?shared=1` narrows the Queues tab to tenant-wide queues (no project), the view the Projects page's "Shared" entry links to.
 */
import { useSearchParams } from 'react-router-dom';
import { Button, PageHeaderTabsProvider, Tabs } from '@/shared/ui';
import { IconProjects } from '@/shared/ui/icons';
import { RunListPage } from './RunListPage';
import { QueuesPage } from './queues/QueuesPage';
import { SHARED_SCOPE_PARAM } from '@/features/projects/queueLinks';
import { PERMISSIONS, usePermissionAnswer } from '@/features/auth/permissions';

/** The Runs page's two tabs. */
const RUNS_TABS = [
  { id: 'runs', label: 'Runs' },
  { id: 'queues', label: 'Work queues' },
] as const;

/**
 * Renders the Runs | Queues tab strip and the active tab's page.
 * @returns The page element.
 * @remarks
 * Steps:
 * 1. Tabs holds the selection in `?tab=` (unknown or missing = Runs).
 * 2. The Runs tab renders the run list; the Queues tab renders the queues page.
 * 3. When `?shared=1` is on the Queues tab, show a "Shared queues" strip with a button back to All projects and render only tenant-wide queues.
 * 4. Permissions are unchanged: each page keeps its own gating (`run.start`, `queue.create`). Queues were open to any signed-in user, so the
 *    route is open too and only the Runs tab needs `runs.view` (without it the strip shows Queues alone); the server still decides every call.
 */
export function RunsPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const shared = searchParams.get(SHARED_SCOPE_PARAM) === '1';

  /** Leaves the Shared view for "All projects" (drops `shared`, keeps the tab and everything else). */
  function showAllProjects(): void {
    const next = new URLSearchParams(searchParams);
    next.delete(SHARED_SCOPE_PARAM);
    setSearchParams(next, { replace: true });
  }

  // Queues were reachable by any signed-in user before they moved here, so the route is open and the Runs tab alone needs `runs.view`.
  const runsAnswer = usePermissionAnswer(PERMISSIONS.runsView);
  if (runsAnswer === 'loading') {
    return (
      <p className="text-sm text-ink-soft" role="status">
        Checking your access…
      </p>
    );
  }
  const tabs = runsAnswer === 'allowed' ? RUNS_TABS : RUNS_TABS.filter((t) => t.id === 'queues');
  const rawTab = searchParams.get('tab');
  const active = tabs.some((t) => t.id === rawTab) ? rawTab : tabs[0].id;

  return (
    <PageHeaderTabsProvider value={<Tabs label="Runs sections" tabs={tabs} urlParam="tab" />}>
      <div role="tabpanel" aria-label={active === 'queues' ? 'Work queues' : 'Runs'}>
        {active === 'queues' ? (
            <div className="flex flex-col gap-4">
              {shared && (
                <div className="flex items-center gap-3 rounded-md border border-line bg-surface-2 px-3 py-2 text-sm text-ink-soft" role="status">
                  <IconProjects size={16} aria-hidden="true" />
                  <span>Showing shared work queues (not tied to a project).</span>
                  <Button size="sm" onClick={showAllProjects}>
                    All projects
                  </Button>
                </div>
              )}
              <QueuesPage sharedOnly={shared} />
            </div>
          ) : (
            <RunListPage />
          )}
      </div>
    </PageHeaderTabsProvider>
  );
}
