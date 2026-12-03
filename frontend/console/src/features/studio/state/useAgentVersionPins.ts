// File: useAgentVersionPins.ts
// Looks up, through the narrow IAgentCatalogClient, what the Agent Catalog says about every agent
// version an open graph pins, so the validator can flag an unpublished or missing pin while the user
// is still editing. It fetches each distinct agent once per change of the set of agents (not on every
// keystroke), and a failed read leaves that agent "unknown" so no pin is guessed at: the server's
// promotion gate remains the authority.
// Updated 2026-11-18 (build-agent-contracts): the same read also yields each pinned version's input and output schemas
// (`computeAgentContracts`, `useAgentVersionInfo`), which drive the typed binding picker, the typed input editor and the
// type-mismatch warning. No extra request: the version already carries `inputSchemaJson` and `outputSchemaJson`.

import { useEffect, useMemo, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { AgentCatalogDetail, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import type { AgentCapability } from '@/shared/api/ICapabilityTypesClient';
import { AGENT_ID_KEY, AGENT_INVOKE_TYPE_ID, AGENT_VERSION_ID_KEY } from '../domain/nodeTypes/agentInvokeNodeType';
import type { AgentContract, AgentPinStatus } from '../domain/nodeTypes/INodeTypeDefinition';
import { ROUTER_TYPE_ID } from '../domain/nodeTypes/routerRules';
import type { WorkflowGraph } from '../domain/types';

/** True for the node types that pin an agent version: an agent step and a Router (17.1a). */
function pinsAgent(nodeType: string): boolean {
  return nodeType === AGENT_INVOKE_TYPE_ID || nodeType === ROUTER_TYPE_ID;
}

/**
 * Computes the pin status of every pinned version in a graph from what has been loaded.
 * @param graph The graph being edited.
 * @param loaded Per lower-case agent id: its detail, or null when the catalog said the agent does not exist. An agent not in the map is unknown.
 * @returns Lower-case agentVersionId to status, only for pins whose agent is known.
 * @remarks
 * Steps:
 * 1. For each agent.invoke or Router node with both ids, skip it when its agent has not been loaded.
 * 2. A missing agent, or a version not in the agent's list, is `not-found`.
 * 3. Otherwise the version's own status maps to `published` or `draft`.
 */
export function computeAgentVersionPins(graph: WorkflowGraph, loaded: ReadonlyMap<string, AgentCatalogDetail | null>): ReadonlyMap<string, AgentPinStatus> {
  const pins = new Map<string, AgentPinStatus>();
  for (const node of graph.nodes) {
    if (!pinsAgent(node.nodeType)) continue;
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
 * Computes the schemas of every pinned version a graph names, from what has been loaded.
 * @param graph The graph being edited.
 * @param loaded Per lower-case agent id: its detail, or null when the agent does not exist.
 * @returns Lower-case agentVersionId to its input and output schema text (null for none), only for versions that were found.
 * @remarks Steps: for each agent.invoke node with both ids whose agent is loaded and lists the version, record that version's two schemas; a missing agent or version is simply absent (unknown).
 */
export function computeAgentContracts(graph: WorkflowGraph, loaded: ReadonlyMap<string, AgentCatalogDetail | null>): ReadonlyMap<string, AgentContract> {
  const contracts = new Map<string, AgentContract>();
  for (const node of graph.nodes) {
    if (!pinsAgent(node.nodeType)) continue;
    const agentId = (node.properties[AGENT_ID_KEY] ?? '').trim().toLowerCase();
    const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
    if (agentId === '' || versionId === '') continue;
    const version = loaded.get(agentId)?.versions.find((v) => v.agentVersionId.toLowerCase() === versionId);
    if (version) contracts.set(versionId, { inputSchemaJson: version.inputSchemaJson ?? null, outputSchemaJson: version.outputSchemaJson ?? null });
  }
  return contracts;
}

/**
 * Computes the capabilities of every pinned version a graph names, from what has been loaded (build-capabilities-17d).
 * @param graph The graph being edited.
 * @param loaded Per lower-case agent id: its detail, or null when the agent does not exist.
 * @returns Lower-case agentVersionId to the version's declared capabilities (empty for a version that declares none), only for versions that were found.
 * @remarks Steps: for each agent.invoke node with both ids whose agent is loaded and lists the version, record its capabilities (an older server that sends none means an empty list).
 */
export function computeAgentCapabilities(graph: WorkflowGraph, loaded: ReadonlyMap<string, AgentCatalogDetail | null>): ReadonlyMap<string, readonly AgentCapability[]> {
  const out = new Map<string, readonly AgentCapability[]>();
  for (const node of graph.nodes) {
    if (!pinsAgent(node.nodeType)) continue;
    const agentId = (node.properties[AGENT_ID_KEY] ?? '').trim().toLowerCase();
    const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
    if (agentId === '' || versionId === '') continue;
    const version = loaded.get(agentId)?.versions.find((v) => v.agentVersionId.toLowerCase() === versionId);
    if (version) out.set(versionId, version.capabilities ?? []);
  }
  return out;
}

/** What the catalog says about the versions an open graph pins. */
export interface AgentVersionInfo {
  /** Published, draft or not found, per lower-case version id. */
  readonly pins: ReadonlyMap<string, AgentPinStatus>;
  /** The input and output schemas, per lower-case version id. */
  readonly contracts: ReadonlyMap<string, AgentContract>;
  /** The capabilities each pinned version declares, per lower-case version id. */
  readonly capabilities: ReadonlyMap<string, readonly AgentCapability[]>;
}

/**
 * React hook: the catalog's answer for each version the graph pins, with its schemas.
 * @param graph The graph being edited.
 * @param client The agent catalog client, or undefined to skip the lookup.
 * @returns The pin statuses (for `NodeValidationContext.agentVersionPins`) and the contracts (for `agentContracts`).
 * @remarks
 * Steps:
 * 1. Collect the distinct agent ids of agent.invoke nodes into one stable key.
 * 2. When the key changes, read each agent not yet loaded: a 404 records "does not exist", any other failure records nothing.
 * 3. Recompute the pin statuses and the contracts from the loaded details and the current graph.
 */
export function useAgentVersionInfo(graph: WorkflowGraph, client: IAgentCatalogClient | undefined): AgentVersionInfo {
  const [loaded, setLoaded] = useState<ReadonlyMap<string, AgentCatalogDetail | null>>(new Map());
  const agentKey = useMemo(() => {
    const ids = graph.nodes.filter((n) => pinsAgent(n.nodeType)).map((n) => (n.properties[AGENT_ID_KEY] ?? '').trim().toLowerCase()).filter((id) => id !== '');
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

  const pins = useMemo(() => computeAgentVersionPins(graph, loaded), [graph, loaded]);
  const contracts = useMemo(() => computeAgentContracts(graph, loaded), [graph, loaded]);
  const capabilities = useMemo(() => computeAgentCapabilities(graph, loaded), [graph, loaded]);
  return useMemo(() => ({ pins, contracts, capabilities }), [pins, contracts, capabilities]);
}

/**
 * React hook: the catalog's answer for each version the graph pins (pin status only).
 * @param graph The graph being edited.
 * @param client The agent catalog client, or undefined to skip the lookup.
 * @returns The pin statuses for `NodeValidationContext.agentVersionPins`.
 */
export function useAgentVersionPins(graph: WorkflowGraph, client: IAgentCatalogClient | undefined): ReadonlyMap<string, AgentPinStatus> {
  return useAgentVersionInfo(graph, client).pins;
}
