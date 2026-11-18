/**
 * File: ConnectorsHub.tsx
 * Added 2026-11-18 (build-connector-framework). The body of the Agent Hub's Connectors tab, now with three sections held
 * in the URL (`?section=catalog|definitions|connections`; no `section` means the built-in catalog, which is unchanged):
 * the built-in catalog (read-only, owned by migrations and the Runner), the tenant's connector DEFINITIONS (data,
 * versioned, published by a second person) and the tenant's CONNECTIONS. Opening an item puts its id in the URL
 * (`?connector=`, `?definition=`, `?connection=`) so it can be linked to and survives a reload. The artifact retention
 * setting for tenant administrators lives at the foot of this tab: the Console has no tenant settings page outside the
 * navigation files, so Agent Hub's connectors area is where it goes.
 */
import { useSearchParams } from 'react-router-dom';
import { Button } from '@/shared/ui';
import { ConnectorDetail } from '../ConnectorDetail';
import { ConnectorsTab } from '../ConnectorsTab';
import { ArtifactRetentionSetting } from './ArtifactParts';
import { ConnectionDetail } from './ConnectionDetail';
import { ConnectionsSection } from './ConnectionsSection';
import { DefinitionDetail } from './DefinitionDetail';
import { DefinitionsSection } from './DefinitionsSection';

/** The sections of the Connectors tab. */
type Section = 'catalog' | 'definitions' | 'connections';

const SECTIONS: { id: Section; label: string }[] = [
  { id: 'catalog', label: 'Built-in catalog' },
  { id: 'definitions', label: 'Definitions' },
  { id: 'connections', label: 'Connections' },
];

/**
 * The Connectors tab body.
 * @returns The section switch and the active section (list or the opened item).
 * @remarks
 * Steps:
 * 1. Read `section` from the URL (unknown or missing means the built-in catalog).
 * 2. Switching section clears the opened item of the others, keeping the rest of the URL (tab, project).
 * 3. Show the opened item when its id is in the URL, else the section's list.
 */
export function ConnectorsHub() {
  const [params, setParams] = useSearchParams();
  const raw = params.get('section');
  const section: Section = raw === 'definitions' || raw === 'connections' ? raw : 'catalog';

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
        for (const k of ['connector', 'definition', 'connection', 'defQ', 'defStatus', 'connDef']) next.delete(k);
        if (id === 'catalog') next.delete('section');
        else next.set('section', id);
        return next;
      },
      { replace: false },
    );
  }

  const connectorType = params.get('connector');
  const definitionId = params.get('definition');
  const connectionId = params.get('connection');

  return (
    <div className="flex flex-col gap-4">
      <div role="group" aria-label="Connector sections" className="flex flex-wrap gap-1">
        {SECTIONS.map((s) => (
          <Button key={s.id} size="sm" variant={section === s.id ? 'primary' : 'secondary'} aria-pressed={section === s.id} onClick={() => choose(s.id)}>
            {s.label}
          </Button>
        ))}
      </div>
      {section === 'catalog' && (connectorType ? <ConnectorDetail connectorType={connectorType} onBack={() => setParam('connector', null)} /> : <ConnectorsTab onOpen={(type) => setParam('connector', type)} />)}
      {section === 'definitions' && (definitionId ? <DefinitionDetail definitionId={definitionId} onBack={() => setParam('definition', null)} /> : <DefinitionsSection onOpen={(id) => setParam('definition', id)} />)}
      {section === 'connections' && (connectionId ? <ConnectionDetail connectionId={connectionId} onBack={() => setParam('connection', null)} /> : <ConnectionsSection onOpen={(id) => setParam('connection', id)} />)}
      {!(connectorType || definitionId || connectionId) && <ArtifactRetentionSetting />}
    </div>
  );
}
