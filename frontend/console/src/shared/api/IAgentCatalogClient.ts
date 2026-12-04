/**
 * File: IAgentCatalogClient.ts
 * Narrow, read-only contract for the Agent Catalog, as Workflow Studio's agent.invoke inspector needs
 * it: list the agents, then read one agent's versions so a Published version can be pinned. It mirrors the
 * Gateway's `GET /api/v1/agents` and `GET /api/v1/agents/{agentId}` (permission `agents.view`) and no more:
 * authoring and publishing belong to the Agent Hub, not here (interface segregation).
 * Updated 2026-11-13 (build-library-console): `IAgentAuthoringClient` extends it with the Agent Hub's reads of
 * the full definition, the writes (create, save draft, publish, archive) and the where-used read. Studio keeps
 * depending only on the narrow read interface; the Agent Hub depends on the extended one.
 */

/** Lifecycle state of an agent version, as the Gateway serialises it. Only Published can be pinned. */
import type { Paged } from './types';
import type { AgentCapability } from './ICapabilityTypesClient';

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
  /** JSON Schema of the agent's input as JSON text (build-agent-contracts); null or absent for a schema-less agent. Frozen once Published. */
  inputSchemaJson?: string | null;
  /** JSON Schema of the output envelope's `result` as JSON text; null or absent for a schema-less agent ({ text }). Frozen once Published. */
  outputSchemaJson?: string | null;
  /** The capabilities this version may use (build-capabilities-17a/17d), each on one fixed connection. Absent on an older server: none. */
  capabilities?: AgentCapability[];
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
  /** How many levels of called agents a run may go below the step's agent (1 to 3). Absent on an older server: 3. */
  maxDelegationDepth?: number;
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

  /**
   * Reads the agents a version pins as delegates ("can call"), with each callee's contract fields (`GET /api/v1/agents/versions/{id}/delegates`).
   * A missing or unreachable version is a 404 `not-found`; callers show nothing then.
   */
  getVersionDelegates(agentVersionId: string): Promise<AgentDelegate[]>;
}

/** One agent kind from `GET /api/v1/agents/kinds` (reference data: the labels and availability come from the server, never from the Console). */
export interface AgentKind {
  code: string;
  /** The chip word (for example "AI"). */
  shortLabel: string;
  /** The full name shown on a choice card. */
  label: string;
  description: string;
  /** True when agents of this kind may be built now. */
  isAvailable: boolean;
  sortOrder: number;
}

/** One callee in a version's delegates view or in the picker (`AgentDelegateInfo` on the server). */
export interface AgentDelegate {
  agentVersionId: string;
  agentId: string;
  agentName: string;
  versionNumber: number;
  /** The callee's kind code (match it against the kinds list for its labels). */
  kind: string;
  description: string | null;
  projectId: string | null;
  /** The callee's input schema as JSON text (the tool's fields), or null. */
  inputSchemaJson: string | null;
  /** The callee's output schema as JSON text, or null. */
  outputSchemaJson: string | null;
  /** True when it may be pinned now. */
  isCallable: boolean;
  /** The refusal code when not callable, else null. */
  refusalCode: string | null;
  /** The server's plain reason when not callable, else null. */
  refusalMessage: string | null;
}

/** The Gateway's AgentSummary in full: what the Agent Hub list shows (a superset of the picker's summary). */
export interface AgentSummary extends AgentCatalogSummary {
  /** The agent's owner (the creator). */
  ownerUserId: string;
  /** The owner's display name, or null when it cannot be resolved. */
  ownerDisplayName: string | null;
  /** The owning project's name, or null for a tenant-wide agent. */
  projectName: string | null;
  createdAt: string;
  latestVersionNumber: number | null;
  /** The id of the version currently being drafted, or null when there is none. */
  draftVersionId: string | null;
  latestPublishedVersionId: string | null;
  /** When the agent was archived, or null. */
  archivedAt: string | null;
  isArchived: boolean;
  /** The kind code of the agent's latest version; null or absent for an agent with no version (or an older server). */
  kind?: string | null;
  /** How many agents the latest version may call; 0 or absent when none (the server sends 0 for a project the caller cannot reach). */
  delegateCount?: number;
}

/** One version of an agent in full (the Gateway's AgentVersionDefinition). Holds no credential value. */
export interface AgentVersionDefinition extends AgentCatalogVersion {
  projectId: string | null;
  systemInstructions: string;
  /** The logical model alias, or null for the default route. */
  modelAlias: string | null;
  maxIterations: number;
  maxContextTokens: number;
  authoredBy: string;
  publishedBy: string | null;
  createdAt: string;
  publishedAt: string | null;
  /** The token a publish must send as `If-Match`: identifies exactly the content that was reviewed. */
  rowVersion: string;
  isArchived: boolean;
  maxToolCallsPerResponse: number;
  maxToolCallsPerNode: number;
  /** The version's kind code (frozen once Published). Absent on an older server. */
  kind?: string;
  /** The published agent versions this version may call (pins). Empty for a project the caller cannot reach. */
  delegateVersionIds?: string[];
}

/** One agent with all of its versions in full (the Gateway's AgentDetail). */
export interface AgentDetail {
  agent: AgentSummary;
  versions: AgentVersionDefinition[];
  /** The tools a template use intended for this agent, with where each stands now (server-computed; absent or empty for an agent not made from a template). */
  intendedTools?: IntendedTool[];
}

/** A tool a template use intended for an agent (build-starter-agents phase 2, revision 2). */
export interface IntendedTool {
  toolId: string;
  name: string;
  /** Status of the tool's newest version, or null when it has none. */
  latestStatus: 'Draft' | 'Published' | null;
  /** The newest Published version, or null while none is published. */
  latestPublishedVersionId: string | null;
}

/** The content of an agent's draft, as the save-draft route takes it. */
export interface AgentDraftInput {
  systemInstructions: string;
  modelAlias: string | null;
  maxIterations: number;
  maxContextTokens: number;
  toolVersionIds: string[];
  maxToolCallsPerResponse: number | null;
  maxToolCallsPerNode: number | null;
  /** The input schema as JSON text, or null for none. The server answers 400 AGENT_SCHEMA_INVALID (with a path per problem) for a schema it cannot enforce. */
  inputSchemaJson?: string | null;
  /** The output (result) schema as JSON text, or null for none. */
  outputSchemaJson?: string | null;
  /** The capabilities the draft declares. The server REPLACES the draft's declarations on every save, so a save that leaves this out clears them. */
  capabilities?: AgentCapability[];
  /** The kind code of the version (a new draft is saved with the kind the person chose). Null or absent keeps the draft's kind. */
  kind?: string | null;
  // `delegateVersionIds` is deliberately NOT sent by the editor: null/absent keeps the draft's pins, and pins change only through addDelegate/removeDelegate.
}

/** One workflow version that pins a version of an agent (a row of `GET /agents/{id}/usage`). */
export interface AgentWorkflowUsage {
  workflowId: string;
  workflowName: string;
  projectId: string | null;
  /** Absent or null when the workflow has no project or the caller cannot reach it. */
  projectName?: string | null;
  workflowVersionId: string;
  workflowVersionNumber: number;
  workflowVersionStatus: string;
  agentVersionId: string;
  agentVersionNumber: number;
}

/** One non-blocking warning the server returns when it publishes an agent version (the version is published either way). */
export interface AgentPublishWarning {
  /** Machine code, for example READ_AND_WRITE_TOOLS_COMBINED. */
  code: string;
  /** The server's wording. */
  message: string;
}

/** What a publish returns: the warnings, empty when the server answered 204. */
export interface AgentPublishResult {
  warnings: AgentPublishWarning[];
}

/** The Agent Hub's agent access: the Studio read interface plus full reads, writes and where-used. */
export interface IAgentAuthoringClient extends IAgentCatalogClient {
  /** Lists agents with owner, project name and status fields (the same route the picker reads). */
  listAgentSummaries(projectId?: string | null): Promise<AgentSummary[]>;

  /** Lists ONE page of agent summaries (the server pages and counts them); `projectId` narrows as in `listAgentSummaries`. */
  listAgentSummariesPage(projectId: string | null | undefined, page: number, pageSize: number): Promise<Paged<AgentSummary>>;

  /** Reads one agent with every version in full, drafts included (404 `not-found` when missing or foreign). */
  getAgentDetail(agentId: string): Promise<AgentDetail>;

  /** Creates an agent owned by the caller; the server takes owner and tenant from the session. Returns the new id. */
  createAgent(input: { projectId: string | null; name: string; description: string | null }): Promise<{ agentId: string }>;

  /**
   * Renames an agent and/or edits its description (`PATCH /api/v1/agents/{agentId}`, permission agents.manage). The id never changes and the
   * change is not versioned: it takes effect immediately. Resolves with the updated agent and its versions. Rejects 400 (blank or over-long
   * name over 200, or description over 1000), 404 (missing or not reachable) and 409 (archived).
   */
  renameAgent(agentId: string, input: { name: string; description: string }): Promise<AgentDetail>;

  /** Saves the draft (edits the current draft, or starts the next version when there is none). Returns the draft's version id. */
  saveAgentDraft(agentId: string, draft: AgentDraftInput): Promise<{ agentVersionId: string }>;

  /**
   * Publishes a draft version, sending `rowVersion` as `If-Match` so exactly the reviewed content is published.
   * Rejects 428 (no token), 400 (malformed), 409 (changed since reviewed, or maker-checker refusal).
   * Resolves with the non-blocking warnings (empty on a 204): the version is published either way.
   */
  publishAgentVersion(agentVersionId: string, rowVersion: string): Promise<AgentPublishResult>;

  /** Archives an agent (idempotent). */
  archiveAgent(agentId: string): Promise<void>;

  /** Lists the workflow versions that pin any version of the agent; workflows in projects the caller cannot reach are omitted by the server. */
  getAgentUsage(agentId: string): Promise<AgentWorkflowUsageList>;

  /** Lists the agent kinds (`GET /api/v1/agents/kinds`), in display order: reference data, no tenant data. */
  listAgentKinds(): Promise<AgentKind[]>;

  /** Lists published, schema-complete agent versions the agent may call, each callable or refused with a code and reason (`GET /api/v1/agents/callable?forAgentId=`). */
  listCallableAgents(forAgentId: string): Promise<AgentDelegate[]>;

  /** Pins a published version as a delegate of a draft version (`PUT versions/{id}/delegates/{delegateVersionId}`, idempotent); resolves with the pins after the change. Refusals are 400 with a code; a published version is 409. */
  addDelegate(agentVersionId: string, delegateVersionId: string): Promise<AgentDelegate[]>;

  /** Removes a delegate pin from a draft version (`DELETE`, idempotent). */
  removeDelegate(agentVersionId: string, delegateVersionId: string): Promise<void>;

  /** Sets the tenant's delegation depth limit, 1 to 3 (`PUT /api/v1/agents/settings/delegation`, tenant administrators only); resolves with the stored settings. */
  setDelegationDepth(maxDelegationDepth: number): Promise<AgentToolCallSettings>;
}

/**
 * The where-used rows for an agent. It is still a plain array; the optional `truncated` flag is set (to true) only when
 * the server says its row cap was reached, so the list may be incomplete. Absent or false means the list is complete.
 */
export type AgentWorkflowUsageList = AgentWorkflowUsage[] & { truncated?: boolean };
