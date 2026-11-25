/**
 * File: ConnectionsPage.tsx
 * Added 2026-11-25 (build-setup-getting-started, owner decision): Configure > Connections. The home of the tenant's connections (with the
 * Add connection wizard) and, under an Advanced tab, connector definitions and the built-in connector catalog. A mailbox connection's own page
 * carries its Email intake tab, so email intakes are reached from the connection. The page is for tenant and project administrators: the
 * route and the nav link need `connectors.manage` (UX only; the server re-checks every call).
 * Updated 2026-11-25 (starter agents 2): a holder of `connectors.publish` without `connectors.manage` (the Approver persona) also opens the page, read-only: the list, a connection and its approval panel
 * with Approve. Add connection and the Advanced tab (definitions, catalog) are not offered to that user, and `?add=1` shows a plain notice (see ConnectorsHub).
 *
 * The page is a thin shell over the existing connector components (they stay in `features/agent-hub/connectors`, where their tests live).
 * State is held in the URL: `?tab=connections|advanced`, `?add=1`, `?connection=`, `?ctab=`, `?section=definitions|catalog`, plus the
 * project scope. The old Agent Hub URLs redirect here (see `LegacyAgentHubRedirect`).
 */
import { useSearchParams } from 'react-router-dom';
import { ProjectDropdown } from '@/shared/ui/ProjectDropdown';
import { Button, PageHeader, Tabs, type TabDef } from '@/shared/ui';
import { IconPlus } from '@/shared/ui/icons';
import { ConnectionDetail } from '@/features/agent-hub/connectors/ConnectionDetail';
import { ConnectorsHub } from '@/features/agent-hub/connectors/ConnectorsHub';
import { useConnectorAccess } from '@/features/agent-hub/connectors/useConnectorAccess';

const TABS: TabDef[] = [
  { id: 'connections', label: 'Connections' },
  { id: 'advanced', label: 'Advanced' },
];

/**
 * The Connections page.
 * @returns The header band with its two tabs and the active tab's body, or just the connection page while one is open.
 * @remarks
 * Steps:
 * 1. Read `connection` and `tab` from the URL. An open connection is a page of its own (its breadcrumb and header), so no band is drawn.
 * 2. Otherwise draw the band: title, project picker, and "Add connection" (Connections tab, `connectors.manage`, wizard not open).
 * 3. A user who can only approve (no manage) sees no tabs, no Add connection and never the Advanced tab.
 * 4. Connections tab shows the list or wizard; Advanced shows Definitions and the Built-in catalog.
 */
export function ConnectionsPage() {
  const [params, setParams] = useSearchParams();
  const access = useConnectorAccess();
  const connectionId = params.get('connection');
  const approveOnly = !access.canManage && access.canPublish;
  const tab = params.get('tab') === 'advanced' && !approveOnly ? 'advanced' : 'connections';

  if (connectionId && tab === 'connections') return <ConnectionDetail connectionId={connectionId} />;

  const addVisible = tab === 'connections' && !params.get('add') && access.canManage;

  return (
    <div className="flex flex-col">
      <PageHeader
        help="connections"
        title="Connections"
        subtitle="The services your tools connect to, and who approved them. A mailbox connection holds its email intake."
        actions={
          <>
            <ProjectDropdown />
            {addVisible && (
              <Button
                variant="primary"
                onClick={() =>
                  setParams((prev) => {
                    const next = new URLSearchParams(prev);
                    next.set('add', '1');
                    return next;
                  })
                }
              >
                <IconPlus size={16} />
                Add connection
              </Button>
            )}
          </>
        }
        tabs={approveOnly ? undefined : <Tabs label="Connections sections" tabs={TABS} urlParam="tab" />}
      />
      <div role="tabpanel" aria-label={tab === 'advanced' ? 'Advanced' : 'Connections'}>
        <ConnectorsHub addInHeader view={tab} />
      </div>
    </div>
  );
}
