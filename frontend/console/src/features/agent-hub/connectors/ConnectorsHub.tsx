/**
 * File: ConnectorsHub.tsx
 * Updated 2026-11-25 (build-setup-getting-started): the hub now lives on Configure > Connections (`/connections`), not Agent Hub. A `view` prop picks
 * what it shows: `connections` (the connections list, wizard and an open connection; no section buttons) or `advanced` (Definitions and the Built-in catalog, with section buttons held in `?section=`).
 * Updated 2026-11-25 (polish part 3): `addInHeader` leaves the Add connection button to the Agent Hub page header band.
 * Added 2026-11-18 (build-connector-framework). The body of the Agent Hub's Connectors tab, now with three sections held
 * in the URL (`?section=catalog|definitions|connections`; no `section` means the built-in catalog, which is unchanged):
 * the built-in catalog (read-only, owned by migrations and the Runner), the tenant's connector DEFINITIONS (data,
 * versioned, published by a second person) and the tenant's CONNECTIONS. Opening an item puts its id in the URL
 * (`?connector=`, `?definition=`, `?connection=`) so it can be linked to and survives a reload. The artifact retention
 * setting for tenant administrators lives at the foot of this tab: the Console has no tenant settings page outside the
 * navigation files, so Agent Hub's connectors area is where it goes.
 * Updated 2026-11-19 (build-connection-wizard): Connections comes first and carries "+ Add connection" (the wizard, held in the URL as
 * `?add=1`). The standalone Definitions screen is no longer a main button: it is an "Advanced: Definitions" link beside them, and a
 * connection's Advanced tab shows its own definition. The Allowed hosts section is gone (2026-11-25, build-destination-simplification): a credential goes only to the destination of the connection a second person approved.
 * Updated 2026-11-25 (starter agents 2): the wizard (`?add=1`) opens only for `connectors.manage`; anyone else (an approver holding only connectors.publish) sees a plain notice instead.
 * Updated 2026-11-20 (polish part 2b): `?add=1&resume=<connectionId>` reopens a Draft in the wizard at Discover; Cancel returns to that connection.
 */
import { useSearchParams } from 'react-router-dom';
import { Alert, Button } from '@/shared/ui';
import { ConnectorDetail } from '../ConnectorDetail';
import { ConnectorsTab } from '../ConnectorsTab';
import { ArtifactRetentionSetting } from './ArtifactParts';
import { ConnectionDetail } from './ConnectionDetail';
import { ConnectionsSection } from './ConnectionsSection';
import { DefinitionDetail } from './DefinitionDetail';
import { DefinitionsSection } from './DefinitionsSection';
import { ConnectionWizard } from './wizard/ConnectionWizard';
import { useConnectorAccess } from './useConnectorAccess';

/** What a user who may approve connections but not change them is told when a create or edit route is opened. */
export const VIEW_AND_APPROVE_ONLY_MESSAGE = 'You can view and approve connections, not change them.';

/** The sections of the Connectors tab. */
type Section = 'catalog' | 'definitions' | 'connections';

/** The Advanced view's sections, listed as buttons. */
const ADVANCED_SECTIONS: { id: Section; label: string }[] = [
  { id: 'definitions', label: 'Definitions' },
  { id: 'catalog', label: 'Built-in catalog' },
];

/**
 * The Connectors tab body.
 * @returns The section switch and the active section (list or the opened item).
 * @remarks
 * Steps:
 * 1. In the `connections` view the section is always connections; in the `advanced` view read `section` from the URL (`catalog`, anything else means definitions).
 * 2. Switching section clears the opened item of the others, keeping the rest of the URL (tab, project).
 * 3. Show the opened item when its id is in the URL, else the section's list.
 */
export function ConnectorsHub({ addInHeader = false, view = 'connections' }: { addInHeader?: boolean; view?: 'connections' | 'advanced' } = {}) {
  const [params, setParams] = useSearchParams();
  const raw = params.get('section');
  const section: Section = view === 'connections' ? 'connections' : raw === 'catalog' ? 'catalog' : 'definitions';

  /** Sets or clears one parameter, keeping the others. */
  function setParam(name: string, value: string | null) {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (value) next.set(name, value);
        else next.delete(name);
        return next;
      },
      { replace: false },
    );
  }

  /** Switches section, dropping the opened item and the section filters. */
  function choose(id: Section) {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        for (const k of ['connector', 'definition', 'connection', 'defQ', 'defStatus', 'connDef', 'add', 'resume', 'ctab']) next.delete(k);
        next.set('section', id);
        return next;
      },
      { replace: false },
    );
  }

  const connectorType = params.get('connector');
  const definitionId = params.get('definition');
  const connectionId = params.get('connection');
  const adding = params.get('add') === '1';
  const canManage = useConnectorAccess().canManage;

  /** Leaves the wizard for the saved connection's page. */
  function openAfterWizard(id: string) {
    setParams((prev) => {
      const next = new URLSearchParams(prev);
      next.delete('add');
      next.delete('resume');
      next.set('connection', id);
      return next;
    });
  }

  /** Leaves the wizard (Cancel); a resumed draft returns to its own page. */
  function closeWizard() {
    setParams((prev) => {
      const next = new URLSearchParams(prev);
      const resume = next.get('resume');
      next.delete('add');
      next.delete('resume');
      if (resume) next.set('connection', resume);
      return next;
    });
  }

  /** Opens a connection on its Tools tab. */
  function openTools(id: string) {
    setParams((prev) => {
      const next = new URLSearchParams(prev);
      next.set('connection', id);
      next.set('ctab', 'tools');
      return next;
    });
  }

  return (
    <div className="flex flex-col gap-4">
      {view === 'advanced' && (
        <div role="group" aria-label="Connector sections" className="flex flex-wrap gap-1">
          {ADVANCED_SECTIONS.map((s) => (
            <Button key={s.id} size="sm" variant={section === s.id ? 'primary' : 'secondary'} aria-pressed={section === s.id} onClick={() => choose(s.id)}>
              {s.label}
            </Button>
          ))}
        </div>
      )}
      {section === 'catalog' && (connectorType ? <ConnectorDetail connectorType={connectorType} onBack={() => setParam('connector', null)} /> : <ConnectorsTab onOpen={(type) => setParam('connector', type)} />)}
      {section === 'definitions' && (definitionId ? <DefinitionDetail definitionId={definitionId} onBack={() => setParam('definition', null)} /> : <DefinitionsSection onOpen={(id) => setParam('definition', id)} />)}
      {section === 'connections' && (connectionId ? <ConnectionDetail connectionId={connectionId} onBack={() => setParam('connection', null)} /> : adding && !canManage ? <Alert tone="info" title="Read-only access">{VIEW_AND_APPROVE_ONLY_MESSAGE}</Alert> : adding ? <ConnectionWizard resumeId={params.get('resume')} onClose={closeWizard} onOpenConnection={openAfterWizard} /> : <ConnectionsSection onOpen={(id) => setParam('connection', id)} onAdd={addInHeader ? undefined : () => setParam('add', '1')} onOpenTools={openTools} />)}
      {view === 'connections' && !(connectionId || adding) && <ArtifactRetentionSetting />}
    </div>
  );
}
