// File: useAgentVersionPins.ts
// Looks up, through the narrow IAgentCatalogClient, what the Agent Catalog says about every agent
// version an open graph pins, so the validator can flag an unpublished or missing pin while the user
// is still editing. It fetches each distinct agent once per change of the set of agents (not on every
// keystroke), and a failed read leaves that agent "unknown" so no pin is guessed at: the server's
// promotion gate remains the authority.

import { useEffect, useMemo, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { AgentCatalogDetail, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import { AGENT_ID_KEY, AGENT_INVOKE_TYPE_ID, AGENT_VERSION_ID_KEY } from '../domain/nodeTypes/agentInvokeNodeType';
import type { AgentPinStatus } from '../domain/nodeTypes/INodeTypeDefinition';
import type { WorkflowGraph } from '../domain/types';

/**
 * Computes the pin status of every pinned version in a graph from what has been loaded.
 * @param graph The graph being edited.
 * @param loaded Per lower-case agent id: its detail, or null when the catalog said the agent does not exist. An agent not in the map is unknown.
 * @returns Lower-case agentVersionId to status, only for pins whose agent is known.
 * @remarks
 * Steps:
 * 1. For each agent.invoke node with both ids, skip it when its agent has not been loaded.
 * 2. A missing agent, or a version not in the agent's list, is `not-found`.
 * 3. Otherwise the version's own status maps to `published` or `draft`.
 */
export function computeAgentVersionPins(graph: WorkflowGraph, loaded: ReadonlyMap<string, AgentCatalogDetail | null>): ReadonlyMap<string, AgentPinStatus> {
  const pins = new Map<string, AgentPinStatus>();
  for (const node of graph.nodes) {
    if (node.nodeType !== AGENT_INVOKE_TYPE_ID) continue;
    const agentId = (node.properties[AGENT_ID_KEY] ?? '').trim().toLowerCase();
    const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
    if (agentId === '' || versionId === '' || !loaded.has(agentId)) continue;
    const detail = loaded.get(agentId);
    const version = detail?.versions.find((v) => v.agentVersionId.toLowerCase() === versionId);
    pins.set(versionId, !version ? 'not-found' : version.status === 'Published' ? 'published' : 'draft');
  }
  return pins;
}

/**
 * React hook: the catalog's answer for each version the graph pins.
 * @param graph The graph being edited.
 * @param client The agent catalog client, or undefined to skip the lookup.
 * @returns The pin statuses for `NodeValidationContext.agentVersionPins`.
 * @remarks
 * Steps:
 * 1. Collect the distinct agent ids of agent.invoke nodes into one stable key.
 * 2. When the key changes, read each agent not yet loaded: a 404 records "does not exist", any other failure records nothing.
 * 3. Recompute the pin statuses from the loaded details and the current graph.
 */
export function useAgentVersionPins(graph: WorkflowGraph, client: IAgentCatalogClient | undefined): ReadonlyMap<string, AgentPinStatus> {
  const [loaded, setLoaded] = useState<ReadonlyMap<string, AgentCatalogDetail | null>>(new Map());
  const agentKey = useMemo(() => {
    const ids = graph.nodes.filter((n) => n.nodeType === AGENT_INVOKE_TYPE_ID).map((n) => (n.properties[AGENT_ID_KEY] ?? '').trim().toLowerCase()).filter((id) => id !== '');
    return [...new Set(ids)].sort().join('|');
  }, [graph]);

  useEffect(() => {
    if (!client || agentKey === '') return undefined;
    let cancelled = false;
    for (const id of agentKey.split('|')) {
      client
        .getAgent(id)
        .then((detail) => {
          if (!cancelled) setLoaded((prev) => new Map(prev).set(id, detail));
        })
        .catch((err: unknown) => {
          if (!cancelled && err instanceof ApiError && err.kind === 'not-found') setLoaded((prev) => new Map(prev).set(id, null));
        });
    }
    return () => {
      cancelled = true;
    };
  }, [client, agentKey]);

  return useMemo(() => computeAgentVersionPins(graph, loaded), [graph, loaded]);
}
