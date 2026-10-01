// File: useConnectorCatalog.ts
// Loads the real connector catalog once per session and builds the node type registry from it -
// the one place Deliverable 1 ("INodeTypeDefinition registry, seeded from
// connectors.ConnectorRegistry/ConnectorCapabilities via the Web API") actually wires a live
// network call into the app. Kept separate from connectorCatalogClient.ts (the raw fetch) and
// registry.ts (the pure assembly function) per SRP - this hook's only job is session lifecycle
// (loading/error/retry state) around those two.

import { useEffect, useState } from 'react';
import { issueDevToken } from '../api/devAuthClient';
import { fetchConnectorCatalog } from '../api/connectorCatalogClient';
import { buildNodeTypeRegistry, type NodeTypeRegistry } from '../domain/nodeTypes/registry';

/** The three states this hook's consumer (StudioPage) renders differently - a loading palette, a working one, or a degraded one that still lets authoring continue. */
export type ConnectorCatalogState =
  | { readonly status: 'loading' }
  | { readonly status: 'ready'; readonly registry: NodeTypeRegistry; readonly connectorTypes: readonly string[] }
  | { readonly status: 'error'; readonly registry: NodeTypeRegistry; readonly message: string };

/**
 * Fetches the real connector catalog and builds the node type registry from it.
 *
 * Steps:
 * 1. Mint a dev-only token (placeholder pending a real IdP, matching the Gateway's own documented
 *    stance) under a fixed local dev identity - Studio has no sign-in flow of its own yet.
 * 2. Fetch the real catalog through it.
 * 3. On any failure (network error, 401, etc.), fall back to a registry built with an EMPTY
 *    connector type list - never a hardcoded list - so toolkit.http's ConnectorType field is
 *    simply unconstrained (schemaValidation.ts's own "empty enum = not yet known" rule) rather
 *    than blocking authoring entirely just because the Gateway is unreachable right now.
 */
export function useConnectorCatalog(): ConnectorCatalogState {
  const [state, setState] = useState<ConnectorCatalogState>({ status: 'loading' });

  useEffect(() => {
    let cancelled = false;

    /** Performs the hook's own documented three-step load (mint token, fetch catalog, build registry), honoring `cancelled` so a result from a stale effect run is never applied after unmount/re-run. */
    async function load(): Promise<void> {
      try {
        const session = await issueDevToken(
          '00000000-0000-0000-0000-0000000000a1',
          '00000000-0000-0000-0000-0000000000a2',
          'Operator',
        );
        const connectors = await fetchConnectorCatalog(session.accessToken);
        if (cancelled) return;
        const connectorTypes = connectors.map((c) => c.connectorType);
        setState({ status: 'ready', registry: buildNodeTypeRegistry(connectorTypes), connectorTypes });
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
  }, []);

  return state;
}
