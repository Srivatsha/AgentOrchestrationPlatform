// File: useConnectorCatalog.ts
// Loads the real connector catalog once per session and builds the node type registry from it -
// the one place Deliverable 1 ("INodeTypeDefinition registry, seeded from
// connectors.ConnectorRegistry/ConnectorCapabilities via the Web API") actually wires a live
// network call into the app. Kept separate from connectorCatalogClient.ts (the raw fetch) and
// registry.ts (the pure assembly function) per SRP - this hook's only job is session lifecycle
// (loading/error/retry state) around those two.
//
// Adapted (2026-10-30) for the Console merge: the standalone Studio app had no sign-in flow of
// its own, so it minted a dev-only token under a fixed placeholder identity before every catalog
// fetch. Inside Console, the user is already signed in via the real AuthContext/tokenStore, and
// `apiFetch` already attaches that real session's bearer token - so this hook no longer mints
// anything; it just calls the catalog client directly.

import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { IConnectorOperationsClient } from '@/shared/api/IConnectorOperationsClient';
import { fetchConnectorCatalog } from '../api/connectorCatalogClient';
import { buildOperationAvailability, type OperationAvailability } from '../domain/nodeTypes/operationFields';
import { buildNodeTypeRegistry, type NodeTypeRegistry } from '../domain/nodeTypes/registry';

/**
 * Reads the operations catalog for Studio validation (added 2026-11-15, build-connector-operations-catalog).
 * @param client The operations catalog client.
 * @returns Every connector with its operations as an availability map, or undefined when the catalog cannot be read
 *   (not known: the Toolkit Action node then skips its availability checks instead of guessing; the editor shows the error).
 * @remarks Steps: list the connector summaries; list each connector's operations; build the map; any failure gives undefined.
 */
async function loadAvailability(client: IConnectorOperationsClient): Promise<OperationAvailability | undefined> {
  try {
    const summaries = await client.listConnectorSummaries();
    const entries = await Promise.all(summaries.map(async (s) => [s.connectorType, await client.listOperations(s.connectorType)] as const));
    return buildOperationAvailability(Object.fromEntries(entries));
  } catch {
    return undefined;
  }
}

/** The three states this hook's consumer (StudioPage) renders differently - a loading palette, a working one, or a degraded one that still lets authoring continue. */
export type ConnectorCatalogState =
  | { readonly status: 'loading' }
  | { readonly status: 'ready'; readonly registry: NodeTypeRegistry; readonly connectorTypes: readonly string[] }
  | { readonly status: 'error'; readonly registry: NodeTypeRegistry; readonly message: string };

/**
 * Fetches the real connector catalog and builds the node type registry from it.
 *
 * Steps:
 * 1. Fetch the real catalog through the signed-in session's own bearer token (attached by
 *    `apiFetch`).
 * 1b. Then read the operations catalog (best effort) so toolkit.http can refuse a Planned connector
 *    or operation; if that read fails the availability is unknown and those checks are skipped.
 * 2. On any failure (network error, 401, etc.), fall back to a registry built with an EMPTY
 *    connector type list - never a hardcoded list - so toolkit.http's ConnectorType field is
 *    simply unconstrained (schemaValidation.ts's own "empty enum = not yet known" rule) rather
 *    than blocking authoring entirely just because the Gateway is unreachable right now.
 */
export function useConnectorCatalog(): ConnectorCatalogState {
  const { connectorOperationsClient } = useClients();
  const [state, setState] = useState<ConnectorCatalogState>({ status: 'loading' });

  useEffect(() => {
    let cancelled = false;

    /** Performs the hook's own documented load (fetch catalog, build registry), honoring `cancelled` so a result from a stale effect run is never applied after unmount/re-run. */
    async function load(): Promise<void> {
      try {
        const connectors = await fetchConnectorCatalog();
        if (cancelled) return;
        const connectorTypes = connectors.map((c) => c.connectorType);
        const availability = await loadAvailability(connectorOperationsClient);
        if (cancelled) return;
        setState({ status: 'ready', registry: buildNodeTypeRegistry(connectorTypes, availability), connectorTypes });
      } catch (err) {
        if (cancelled) return;
        setState({
          status: 'error',
          registry: buildNodeTypeRegistry([]),
          message: err instanceof Error ? err.message : 'Failed to load the connector catalog.',
        });
      }
    }

    void load();
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return state;
}
