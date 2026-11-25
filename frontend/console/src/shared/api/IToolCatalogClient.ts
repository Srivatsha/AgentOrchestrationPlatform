/**
 * File: IToolCatalogClient.ts
 * Added 2026-11-13 (build-library-console). The Agent Hub's narrow contract for the tool catalog, mirroring the
 * Gateway's `ToolsController` (`/api/v1/tools`). No type here can hold a credential VALUE: a tool version carries
 * only a credential target type and a scope NAME (a pointer the Credential Broker resolves at run time).
 * Tools have no owner column on the server, so there is deliberately no owner field here.
 */

/** Lifecycle state of a tool version. */
import type { Paged } from './types';

export type ToolVersionStatus = 'Draft' | 'Published';

/** Whether a tool only reads or can change something outside the platform. */
export type ToolSideEffect = 'ReadOnly' | 'Write';

/** One tool in the list (the Gateway's ToolSummary). */
export interface ToolSummary {
  toolId: string;
  projectId: string | null;
  name: string;
  description: string;
  createdAt: string;
  latestVersionNumber: number | null;
  draftVersionId: string | null;
  latestPublishedVersionId: string | null;
  latestPublishedVersionNumber: number | null;
  /** The owning project's name, or null for a tenant-wide tool. */
  projectName: string | null;
  /** When the tool was archived, or null. */
  archivedAt: string | null;
  isArchived: boolean;
  /** The latest version's side effect, when the server reports it on the list (the Tools tab then needs no extra read). */
  latestSideEffect?: ToolSideEffect | null;
}

/** One version of a tool in full (the Gateway's ToolVersionDefinition). */
export interface ToolVersionDefinition {
  toolVersionId: string;
  toolId: string;
  projectId: string | null;
  toolName: string;
  toolDescription: string;
  versionNumber: number;
  status: ToolVersionStatus;
  connectorType: string;
  operationConfigJson: string;
  inputSchemaJson: string;
  sideEffect: ToolSideEffect;
  /** Credential target type, or null. A name, never a secret. */
  credentialTargetType: string | null;
  /** Credential scope name, or null. A name, never a secret. */
  credentialScopeName: string | null;
  authoredBy: string;
  publishedBy: string | null;
  createdAt: string;
  publishedAt: string | null;
  /** The token a publish must send as `If-Match`. */
  rowVersion: string;
  isArchived: boolean;
  /** The connector operation the version names, or null (HttpApi then means `request`). */
  connectorOperationKey?: string | null;
  /** The operation the version effectively uses: the stored key, else the connector's default (HttpApi `request`), else null. */
  effectiveOperationKey?: string | null;
  /** Catalog status of the effective operation (Available or Planned), or null when none is resolved. */
  operationStatus?: string | null;
  /** Definition-backed tool (build-connector-framework): the pinned Published definition version, or null for a built-in tool. */
  connectorDefinitionVersionId?: string | null;
  /** Definition-backed tool: the tenant connection the tool runs against. */
  connectionId?: string | null;
  /** Definition-backed tool: the operation key inside the pinned definition version. */
  definitionOperationKey?: string | null;
  /** Definition-backed tool: the tool-level record cap (1 to 1,000), or null for the connection's. */
  maxRecordsPerCall?: number | null;
  /** Definition-backed tool: the parameter values the tool fixes, as JSON object text (frozen at publish), or null. */
  fixedParametersJson?: string | null;
  /** True when the version runs a connector definition (never the legacy request path). */
  isDefinitionBacked?: boolean;
  /** Why a definition-backed version cannot run now (for example DEFINITION_VERSION_NOT_PUBLISHED), or null. */
  definitionRefusalCode?: string | null;
}

/** One tool with all of its versions. */
export interface ToolDetail {
  tool: ToolSummary;
  versions: ToolVersionDefinition[];
}

/** The content of a tool's draft, as the save-draft route takes it. */
export interface ToolDraftInput {
  connectorType: string;
  operationConfigJson: string;
  inputSchemaJson: string;
  sideEffect: ToolSideEffect;
  credentialTargetType: string | null;
  credentialScopeName: string | null;
  /** The connector operation this tool performs; omitted or null means the connector's default. A Planned operation is refused (OPERATION_NOT_AVAILABLE). */
  connectorOperationKey?: string | null;
  /** Definition-backed tool: the three pin fields go together or not at all. */
  connectorDefinitionVersionId?: string;
  connectionId?: string;
  definitionOperationKey?: string;
  /** Definition-backed tool: optional tool-level record cap, 1 to 1,000. */
  maxRecordsPerCall?: number;
  /** Definition-backed tool: parameter values the tool fixes (a JSON object; omitted when none). The model is never offered these. */
  fixedParameters?: Record<string, string | number | boolean | { credentialScope: string; field: string } | { credentialAsset: string; field: string }>;
}

/** One agent version that pins a version of a tool (a row of `GET /tools/{id}/usage`). */
export interface ToolAgentUsage {
  agentId: string;
  agentName: string;
  agentProjectId: string | null;
  agentVersionId: string;
  agentVersionNumber: number;
  agentVersionStatus: string;
  toolVersionId: string;
  toolVersionNumber: number;
}

/** Tool catalog access for the Agent Hub. Rejects with an `ApiError` (a 403 has kind `forbidden`). */
export interface IToolCatalogClient {
  /**
   * Lists the tenant's tools. `includeArchived` is sent only by callers holding `tools.archive`; anyone else
   * would get a 403 rather than a shorter list.
   */
  listTools(options?: { projectId?: string | null; includeArchived?: boolean }): Promise<ToolSummary[]>;

  /** Lists ONE page of tools (the server pages and counts them after the project and archived filters). */
  listToolsPage(options: { projectId?: string | null; includeArchived?: boolean } | undefined, page: number, pageSize: number): Promise<Paged<ToolSummary>>;

  /** Reads one tool with every version (works for an archived tool). */
  getTool(toolId: string): Promise<ToolDetail>;

  /** Reads one tool version by id (used to name a pinned version that is no longer the latest). */
  getToolVersion(toolVersionId: string): Promise<ToolVersionDefinition>;

  /** Creates a tool; a name already used in the tenant is a 409. */
  createTool(input: { projectId: string | null; name: string; description: string }): Promise<{ toolId: string }>;

  /** Saves the tool's draft (edits the current draft, or starts the next version). */
  saveToolDraft(toolId: string, draft: ToolDraftInput): Promise<{ toolVersionId: string }>;

  /** Publishes a draft with `rowVersion` as `If-Match`; 428/400/409 as for agents; maker-checker applies to Write or credentialed tools. */
  publishToolVersion(toolVersionId: string, rowVersion: string): Promise<void>;

  /** Archives a tool. Needs `tools.archive` (Admin only); reversible with `unarchiveTool`. */
  archiveTool(toolId: string): Promise<void>;

  /** Restores an archived tool. Needs `tools.archive`. */
  unarchiveTool(toolId: string): Promise<void>;

  /** Lists the agent versions that pin any version of the tool. */
  getToolUsage(toolId: string): Promise<ToolAgentUsage[]>;
}
