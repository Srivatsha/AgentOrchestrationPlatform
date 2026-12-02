/**
 * File: useCapabilityData.ts
 * Added 2026-12-02 (build-capabilities-17d). One hook that loads what the capability screens need, all from existing server routes:
 * the capability list (`GET /api/v1/capability-types`) and the tenant's connections joined with their definitions' engine (so a capability
 * can be offered only the connections of the engine it needs: the engine comes from the definition, never from a list in the Console).
 * A connection list that cannot be read (for example no permission) is not fatal: the capability list still shows, and connections the
 * Console cannot name are shown as "a connection you cannot see".
 */
import { useMemo } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { CapabilityType } from '@/shared/api/ICapabilityTypesClient';
import { useHubLoad, type HubLoad } from '../useHubLoad';

/** One connection a capability can use, with what the dialog needs to filter and explain it. */
export interface ConnectionChoice {
  connectionId: string;
  name: string;
  /** The engine of the connection's definition (Browser, Relational, ...), or null when it could not be read. */
  engine: string | null;
  /** True when the connection is not archived and has an approved (Active) revision: only these can be declared. */
  isUsable: boolean;
  /** The login pair of the connection (names only), to offer only the Credential assets that match it. */
  credentialTargetType: string | null;
  credentialScopeName: string | null;
}

/** What the capability screens load. */
export interface CapabilityData {
  /** The server's capability list. */
  types: HubLoad<CapabilityType[]>;
  /** The connections, or an empty list with `readable` false when the caller could not read them. */
  connections: { readable: boolean; loading: boolean; items: ConnectionChoice[] };
  /** Reloads the capability list. */
  reloadTypes(): void;
}

/**
 * Loads the capability list and the connections.
 * @returns The two loads in one object.
 * @remarks
 * Steps:
 * 1. Read the capability list through the capability client.
 * 2. Read the connections and the definitions together; a failure of either leaves the connections unreadable (the screen still works).
 * 3. Join each connection to its definition's engine and turn on `isUsable` for non-archived connections with an Active revision.
 */
export function useCapabilityData(): CapabilityData {
  const { capabilityTypesClient, connectionsClient, connectorDefinitionsClient } = useClients();
  const types = useHubLoad(() => capabilityTypesClient.listTypes(), [capabilityTypesClient]);
  const connections = useHubLoad(async () => {
    const [list, definitions] = await Promise.all([connectionsClient.listConnections({}), connectorDefinitionsClient.listDefinitions({})]);
    const engines = new Map(definitions.map((d) => [d.definitionId, d.engine]));
    return list.map<ConnectionChoice>((c) => ({
      connectionId: c.connectionId,
      name: c.name,
      engine: engines.get(c.definitionId) ?? null,
      isUsable: !c.isArchived && c.activeRevisionId !== null,
      credentialTargetType: c.credentialTargetType ?? null,
      credentialScopeName: c.credentialScopeName ?? null,
    }));
  }, [connectionsClient, connectorDefinitionsClient]);

  return useMemo<CapabilityData>(
    () => ({
      types: types.state,
      connections: { readable: connections.state.status === 'ready', loading: connections.state.status === 'loading', items: connections.state.status === 'ready' ? connections.state.data : [] },
      reloadTypes: types.reload,
    }),
    [types.state, types.reload, connections.state],
  );
}
