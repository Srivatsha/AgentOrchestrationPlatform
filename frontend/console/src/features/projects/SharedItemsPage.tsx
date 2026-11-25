/**
 * File: SharedItemsPage.tsx
 * The Projects page's "Shared" entry (`/projects/shared`, build-console-nav-consolidation): the tenant-wide items that belong to no
 * project. Its Assets tab is the assets page narrowed to project-less assets (create, edit and delete keep their own gating); its
 * Queues tab links to Runs > Queues narrowed to shared queues, because queues live in Runs now. It is not a project: it has no
 * members, metrics or archive, and the nav scope never treats `shared` as a project id.
 * Updated 2026-11-25 (build-setup-getting-started): the tab strip starts with "Projects" (back to the list), so Projects and Shared are reached
 * from the same strip on both pages; the Assets | Queues choice stays in `?tab=`.
 */
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { EmptyState, PageHeader, Tabs, buttonClass } from '@/shared/ui';
import { IconQueues } from '@/shared/ui/icons';
import { AssetsPage } from './AssetsPage';
import { queuesTabLink } from './queueLinks';

/** The Shared entry's tabs. */
const SHARED_TABS = [
  { id: 'assets', label: 'Assets' },
  { id: 'queues', label: 'Queues' },
] as const;

/**
 * Renders the Shared entry: a header with a way back to the project list, then Assets | Queues.
 * @returns The page element.
 * @remarks
 * Steps:
 * 1. Show a breadcrumb back to Projects and a subtitle saying these items belong to no project.
 * 2. Tabs holds the selection in `?tab=` (Assets by default).
 * 3. Assets renders the shared-only assets page; Queues renders a panel linking to Runs > Queues filtered to shared.
 */
export function SharedItemsPage() {
  const [params, setParams] = useSearchParams();
  const navigate = useNavigate();
  const active = params.get('tab') === 'queues' ? 'queues' : 'assets';
  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="projects"
        title="Shared"
        subtitle="Assets and queues that belong to the whole tenant, not to one project."
        breadcrumbs={[{ label: 'Projects', to: '/projects' }, { label: 'Shared' }]}
        tabs={
          <Tabs
            label="Shared sections"
            tabs={[{ id: 'projects', label: 'Projects' }, ...SHARED_TABS]}
            value={active}
            onChange={(id) => {
              if (id === 'projects') navigate('/projects');
              else setParams(id === 'assets' ? {} : { tab: id }, { replace: true });
            }}
          />
        }
      />
      <div role="tabpanel" aria-label={active === 'queues' ? 'Queues' : 'Assets'}>
        {active === 'queues' ? (
            <EmptyState
              icon={<IconQueues size={28} />}
              title="Shared queues live in Runs"
              description="Queues are managed on the Runs page. Open the Queues tab to see the queues that belong to no project."
              action={
                <Link to={queuesTabLink('shared')} className={buttonClass('primary', 'sm')}>
                  Open shared queues
                </Link>
              }
            />
          ) : (
            <AssetsPage sharedOnly />
          )}
      </div>
    </div>
  );
}
