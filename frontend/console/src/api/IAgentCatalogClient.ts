/**
 * File: IAgentCatalogClient.ts
 * Narrow, read-only contract for the Agent Catalog, as Workflow Studio's agent.invoke inspector needs
 * it: list the agents, then read one agent's versions so a Published version can be pinned. It mirrors the
 * Gateway's `GET /api/v1/agents` and `GET /api/v1/agents/{agentId}` (permission `agents.view`) and no more:
 * authoring and publishing belong to the Library, not here (interface segregation).
 */

/** Lifecycle state of an agent version, as the Gateway serialises it. Only Published can be pinned. */
export type AgentVersionStatus = 'Draft' | 'Published';

/** One agent in the list (the fields the picker uses from the Gateway's AgentSummary). */
export interface AgentCatalogSummary {
  agentId: string;
  projectId: string | null;
  name: string;
  description: string | null;
  latestPublishedVersionNumber: number | null;
}

/** One version of an agent (the fields the picker and the pin check use from AgentVersionDefinition). */
export interface AgentCatalogVersion {
  agentVersionId: string;
  agentId: string;
  agentName: string;
  versionNumber: number;
  status: AgentVersionStatus;
  /** The tool versions the agent may call (its allow-list), by id. */
  toolVersionIds: string[];
}

/** One agent with all of its versions. */
export interface AgentCatalogDetail {
  agent: AgentCatalogSummary;
  versions: AgentCatalogVersion[];
}

/** Read-only Agent Catalog access for Studio. Rejects with an `ApiError` (a 403 has kind `forbidden`). */
export interface IAgentCatalogClient {
  /** Lists the tenant's non-archived agents; with `projectId`, that project's agents plus tenant-wide ones. */
  listAgents(projectId?: string | null): Promise<AgentCatalogSummary[]>;

  /** Reads one agent with all of its versions (a missing or foreign agent is a 404 `not-found` error). */
  getAgent(agentId: string): Promise<AgentCatalogDetail>;
}
