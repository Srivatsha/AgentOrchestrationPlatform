/**
 * File: ClientProvider.tsx
 * Supplies `IWorkflowRunReadClient`/`IApprovalClient` instances to the component tree via React
 * context (DIP -- components never import `fetch`/`axios`/`HttpWorkflowRunReadClient` directly).
 * Defaults to the real HTTP-backed implementations; component tests override `clients` with a
 * hand-written fake implementing the same interfaces (LSP -- any implementation is swappable
 * behind this context without a consuming hook's behavior changing), never by mocking the
 * network layer.
 */
import { createContext, useContext, useMemo, type ReactNode } from 'react';
import { HttpApprovalClient } from '../api/HttpApprovalClient';
import { HttpWorkflowRunReadClient } from '../api/HttpWorkflowRunReadClient';
import { HttpDashboardClient } from '../api/HttpDashboardClient';
import { HttpProjectClient } from '../api/HttpProjectClient';
import { HttpQueueClient } from '../api/HttpQueueClient';
import { HttpAssetClient } from '../api/HttpAssetClient';
import { HttpPersonaClient } from '../api/HttpPersonaClient';
import { HttpAgentCatalogClient } from '../api/HttpAgentCatalogClient';
import type { IAgentCatalogClient } from '../api/IAgentCatalogClient';
import type { IAgentAuthoringClient } from '../api/IAgentCatalogClient';
import { HttpToolCatalogClient } from '../api/HttpToolCatalogClient';
import type { IToolCatalogClient } from '../api/IToolCatalogClient';
import { HttpConnectorCatalogClient } from '../api/HttpConnectorCatalogClient';
import type { IConnectorCatalogClient } from '../api/IConnectorCatalogClient';
import { HttpConnectorOperationsClient } from '../api/HttpConnectorOperationsClient';
import type { IConnectorOperationsClient } from '../api/IConnectorOperationsClient';
import { HttpArtifactClient, HttpConnectionsClient, HttpConnectorDefinitionsClient } from '../api/HttpConnectorFrameworkClients';
import type { IArtifactClient, IConnectionsClient, IConnectorDefinitionsClient } from '../api/IConnectorFrameworkClient';
import { HttpNodeTypeReferenceClient } from '../api/HttpNodeTypeReferenceClient';
import type { INodeTypeReferenceClient } from '../api/INodeTypeReferenceClient';
import { HttpRunStepDetailsClient } from '../api/HttpRunStepDetailsClient';
import type { IRunStepDetailsClient } from '../api/IRunStepDetailsClient';
import { HttpRunsClient, type IRunTimelineReadClient, type IWorkflowRunControlClient } from '../studio/api/runsClient';
import { HttpWorkflowDefinitionClient, type IWorkflowDefinitionClient } from '../studio/api/workflowDefinitionClient';
import { HttpVersionsClient, type IVersionsClient } from '../studio/api/versionsClient';
import { HttpWorkflowLayoutClient, type IWorkflowLayoutClient } from '../studio/api/workflowLayoutClient';
import { HttpPromotionClient, type IPromotionClient } from '../studio/api/promotionClient';
import { HttpTriggersClient, type ITriggersClient } from '../studio/api/triggersClient';
import { HttpReleaseOverviewClient, type IReleaseOverviewClient } from '../release/api/releaseOverviewClient';
import { HttpLlmSettingsClient } from '../api/HttpLlmSettingsClient';
import type { ILlmSettingsClient } from '../api/ILlmSettingsClient';
import { HttpUsageClient } from '../api/HttpUsageClient';
import type { IUsageClient } from '../api/IUsageClient';
import type { IApprovalClient } from '../api/IApprovalClient';
import type { IWorkflowRunReadClient } from '../api/IWorkflowRunReadClient';
import type { IDashboardClient } from '../api/IDashboardClient';
import type { IProjectClient } from '../api/IProjectClient';
import type { IQueueClient } from '../api/IQueueClient';
import type { IAssetClient } from '../api/IAssetClient';
import type { IPersonaClient } from '../api/IPersonaClient';
import { HttpAdminUsersClient } from '../api/HttpAdminUsersClient';
import type { IAdminUsersClient } from '../api/IAdminUsersClient';

/** Every client interface a data-fetching hook in this app depends on. */
export interface Clients {
  workflowRunReadClient: IWorkflowRunReadClient;
  approvalClient: IApprovalClient;
  dashboardClient: IDashboardClient;
  projectClient: IProjectClient;
  queueClient: IQueueClient;
  assetClient: IAssetClient;
  personaClient: IPersonaClient;
  /** Admin user list, persona holders and the name-only directory (build-admin-users). */
  adminUsersClient: IAdminUsersClient;
  /** Read-only agent catalog, for Studio's agent.invoke inspector and pin check. */
  agentCatalogClient: IAgentCatalogClient;
  /** Agent Hub: agent authoring (full reads, save draft, publish, archive, where-used). The same HTTP client as the catalog read (build-library-console). */
  agentAuthoringClient: IAgentAuthoringClient;
  /** Agent Hub: the tool catalog (list, versions, drafts, publish, archive and unarchive, where-used). */
  toolCatalogClient: IToolCatalogClient;
  /** Agent Hub: the read-only connector catalog. */
  connectorCatalogClient: IConnectorCatalogClient;
  /** Agent Hub and the tool editor: the connector operations catalog (counts, operations, Available or Planned). */
  connectorOperationsClient: IConnectorOperationsClient;
  /** Agent Hub: tenant connector definitions, versions, import and export (build-connector-framework). */
  connectorDefinitionsClient: IConnectorDefinitionsClient;
  /** Agent Hub: tenant connections, revisions and test connection (build-connector-framework). */
  connectionsClient: IConnectionsClient;
  /** Artifact metadata, download and the retention setting (build-connector-framework). */
  artifactClient: IArtifactClient;
  /** Agent Hub and Workflow Studio: the server's node type descriptors (`GET /api/v1/node-types`). */
  nodeTypeReferenceClient: INodeTypeReferenceClient;
  /** Write operations on runs (start, cancel, run again). Only the views that act on runs read this one (ISP). */
  runControlClient: IWorkflowRunControlClient;
  /** A run's per-node timeline: Studio's shared timeline read. */
  runTimelineClient: IRunTimelineReadClient;
  /** One step's input, output, attempts and LLM usage, read only when the step details drawer opens a step. */
  runStepDetailsClient: IRunStepDetailsClient;
  /** Workflow definitions, for the run filters and the Start-a-run picker (Studio's client). */
  workflowDefinitionClient: IWorkflowDefinitionClient;
  /** Which version is promoted, for the Start-a-run dialog (Studio's client). */
  versionsClient: IVersionsClient;
  /** A workflow's saved canvas layout, so the run visualizer draws the graph as Studio does (read only). */
  workflowLayoutClient: IWorkflowLayoutClient;
  /** The release console's tenant-wide overview (read-only, separate from the write clients). */
  releaseOverviewClient: IReleaseOverviewClient;
  /** Promote and roll back, for the release page's Promotions tab (the write side). */
  promotionClient: IPromotionClient;
  /** A workflow's triggers, for the release page's Triggers tab. */
  triggersClient: ITriggersClient;
  /** LLM routing table, require-project-keys setting and provider key slots (build-llm-provider-settings). */
  llmSettingsClient: ILlmSettingsClient;
  /** The LLM usage report (build-llm-provider-settings). */
  usageClient: IUsageClient;
}

const ClientContext = createContext<Clients | null>(null);

/** Builds the default, real-HTTP-backed client set. */
function defaultClients(): Clients {
  // One HttpRunsClient serves both run interfaces: Studio's client is the only runs client.
  const runsClient = new HttpRunsClient();
  const agentClient = new HttpAgentCatalogClient();
  return {
    workflowRunReadClient: new HttpWorkflowRunReadClient(),
    approvalClient: new HttpApprovalClient(),
    dashboardClient: new HttpDashboardClient(),
    projectClient: new HttpProjectClient(),
    queueClient: new HttpQueueClient(),
    assetClient: new HttpAssetClient(),
    personaClient: new HttpPersonaClient(),
    adminUsersClient: new HttpAdminUsersClient(),
    agentCatalogClient: agentClient,
    agentAuthoringClient: agentClient,
    toolCatalogClient: new HttpToolCatalogClient(),
    connectorCatalogClient: new HttpConnectorCatalogClient(),
    connectorOperationsClient: new HttpConnectorOperationsClient(),
    connectorDefinitionsClient: new HttpConnectorDefinitionsClient(),
    connectionsClient: new HttpConnectionsClient(),
    artifactClient: new HttpArtifactClient(),
    nodeTypeReferenceClient: new HttpNodeTypeReferenceClient(),
    runControlClient: runsClient,
    runTimelineClient: runsClient,
    runStepDetailsClient: new HttpRunStepDetailsClient(),
    workflowDefinitionClient: new HttpWorkflowDefinitionClient(),
    versionsClient: new HttpVersionsClient(),
    workflowLayoutClient: new HttpWorkflowLayoutClient(),
    releaseOverviewClient: new HttpReleaseOverviewClient(),
    promotionClient: new HttpPromotionClient(),
    triggersClient: new HttpTriggersClient(),
    llmSettingsClient: new HttpLlmSettingsClient(),
    usageClient: new HttpUsageClient(),
  };
}

/**
 * Provides client instances to the tree.
 * @param clients Partially overrides the default real clients -- tests pass hand-written fakes
 * for the interfaces they exercise; any field left out falls back to its real HTTP implementation
 * (harmless in a unit test, since an untouched page never calls it).
 * @param children The subtree that will consume `useClients`.
 */
export function ClientProvider({ clients, children }: { clients?: Partial<Clients>; children: ReactNode }) {
  const value = useMemo(() => ({ ...defaultClients(), ...clients }), [clients]);
  return <ClientContext.Provider value={value}>{children}</ClientContext.Provider>;
}

/** Reads the current client set. Must be called under `ClientProvider`. */
export function useClients(): Clients {
  const ctx = useContext(ClientContext);
  if (!ctx) {
    throw new Error('useClients must be used within a ClientProvider.');
  }
  return ctx;
}
