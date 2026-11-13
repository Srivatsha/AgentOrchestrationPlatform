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
  /** Most tool calls the model may make in one response (1-64). Absent on data from before the caps existed. */
  maxToolCallsPerResponse?: number;
  /** Most tool calls one agent.invoke step may make in total (1-1000). Absent on data from before the caps existed. */
  maxToolCallsPerNode?: number;
}

/** The tenant-wide tool-call maximum (`GET /api/v1/agents/settings`); only tenant administrators may read it. */
export interface AgentToolCallSettings {
  maxToolCallsPerResponse: number;
  maxToolCallsPerNode: number;
  isPlatformDefault: boolean;
  platformDefaultMaxToolCallsPerResponse: number;
  platformDefaultMaxToolCallsPerNode: number;
  updatedAt: string | null;
  updatedByUserId: string | null;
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

  /**
   * Reads the tenant's tool-call maximum. Needs `agents.manage` and a tenant administrator, so most callers
   * get a 403 (`forbidden`); callers must treat any rejection as "maximum not shown", never as a failure.
   */
  getToolCallSettings(): Promise<AgentToolCallSettings>;
}
