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
import { HttpApprovalClient } from './HttpApprovalClient';
import { HttpWorkflowRunReadClient } from './HttpWorkflowRunReadClient';
import { HttpDashboardClient } from './HttpDashboardClient';
import { HttpProjectClient } from './HttpProjectClient';
import { HttpQueueClient } from './HttpQueueClient';
import { HttpAssetClient } from './HttpAssetClient';
import { HttpPersonaClient } from './HttpPersonaClient';
import { HttpAgentCatalogClient } from './HttpAgentCatalogClient';
import type { IAgentCatalogClient } from './IAgentCatalogClient';
import type { IAgentAuthoringClient } from './IAgentCatalogClient';
import { HttpAgentTemplateClient } from './HttpAgentTemplateClient';
import type { IAgentTemplateClient } from './IAgentTemplateClient';
import { HttpToolCatalogClient } from './HttpToolCatalogClient';
import { HttpTablePreviewClient } from './HttpTablePreviewClient';
import type { ITablePreviewClient } from './ITablePreviewClient';
import type { IToolCatalogClient } from './IToolCatalogClient';
import { HttpConnectorCatalogClient } from './HttpConnectorCatalogClient';
import type { IConnectorCatalogClient } from './IConnectorCatalogClient';
import { HttpConnectorOperationsClient } from './HttpConnectorOperationsClient';
import type { IConnectorOperationsClient } from './IConnectorOperationsClient';
import { HttpArtifactClient, HttpConnectionsClient, HttpConnectorDefinitionsClient } from './HttpConnectorFrameworkClients';
import type { IArtifactClient, IConnectionsClient, IConnectorDefinitionsClient } from './IConnectorFrameworkClient';
import { HttpConnectionWizardClient, HttpCredentialScopesClient } from './HttpConnectionWizardClients';
import type { IConnectionWizardClient, ICredentialScopesClient } from './IConnectionWizardClient';
import { HttpConnectionDataClient } from './HttpConnectionDataClient';
import type { IConnectionDataClient } from './IConnectionDataClient';
import { HttpCredentialLoginsClient } from './HttpCredentialLoginsClient';
import type { ICredentialLoginsClient } from './ICredentialLoginsClient';
import { HttpProjectLinksClient } from './HttpProjectLinksClient';
import type { IProjectLinksClient } from './IProjectLinksClient';
import { HttpIntakeClient } from './HttpIntakeClient';
import type { IIntakeClient } from './IIntakeClient';
import { HttpNodeTypeReferenceClient } from './HttpNodeTypeReferenceClient';
import type { INodeTypeReferenceClient } from './INodeTypeReferenceClient';
import { HttpRunStepDetailsClient } from './HttpRunStepDetailsClient';
import type { IRunStepDetailsClient } from './IRunStepDetailsClient';
import { HttpRunStepsClient } from './HttpRunStepsClient';
import type { IRunStepsClient } from './IRunStepsClient';
import { HttpRunsClient, type IRunTimelineReadClient, type IWorkflowRunControlClient } from '@/features/studio/api/runsClient';
import { HttpWorkflowDefinitionClient, type IWorkflowDefinitionClient } from '@/features/studio/api/workflowDefinitionClient';
import { HttpVersionsClient, type IVersionsClient } from '@/features/studio/api/versionsClient';
import { HttpWorkflowLayoutClient, type IWorkflowLayoutClient } from '@/features/studio/api/workflowLayoutClient';
import { HttpPromotionClient, type IPromotionClient } from '@/features/studio/api/promotionClient';
import { HttpTriggersClient, type ITriggersClient } from '@/features/studio/api/triggersClient';
import { HttpReleaseOverviewClient, type IReleaseOverviewClient } from '@/features/release/api/releaseOverviewClient';
import { HttpLlmSettingsClient } from './HttpLlmSettingsClient';
import type { ILlmSettingsClient } from './ILlmSettingsClient';
import { HttpUsageClient } from './HttpUsageClient';
import type { IUsageClient } from './IUsageClient';
import type { IApprovalClient } from './IApprovalClient';
import type { IWorkflowRunReadClient } from './IWorkflowRunReadClient';
import type { IDashboardClient } from './IDashboardClient';
import type { IProjectClient } from './IProjectClient';
import type { IQueueClient } from './IQueueClient';
import type { IAssetClient } from './IAssetClient';
import type { IPersonaClient } from './IPersonaClient';
import { HttpAdminUsersClient } from './HttpAdminUsersClient';
import type { IAdminUsersClient } from './IAdminUsersClient';
import { HttpSecretHealthClient } from './HttpSecretHealthClient';
import type { ISecretHealthClient } from './ISecretHealthClient';
import { HttpCapabilityTypesClient } from './HttpCapabilityTypesClient';
import type { ICapabilityTypesClient } from './ICapabilityTypesClient';
import { HttpApprovalSettingsClient } from './HttpApprovalSettingsClient';
import type { IApprovalSettingsClient } from './IApprovalSettingsClient';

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
  /** Agent Hub: the shipped agent templates (list, preview, use) (build-starter-agents). */
  agentTemplateClient: IAgentTemplateClient;
  /** Agent Hub: the tool catalog (list, versions, drafts, publish, archive and unarchive, where-used). */
  toolCatalogClient: IToolCatalogClient;
  /** Workflow Studio: the sample-file preview of a Read table step (build-tabular-file-reading). */
  tablePreviewClient: ITablePreviewClient;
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
  /** The connection wizard: type cards, one-transaction save, tests, import by URL, the one approval, draft tools (build-connection-wizard). */
  connectionWizardClient: IConnectionWizardClient;
  /** A relational connection's Data tab: items, query check, save, add tables and the query test (build-project-connections-b). */
  connectionDataClient: IConnectionDataClient;
  /** The credential scope picker (build-connection-wizard; the allowed-hosts screen and routes are gone). */
  credentialScopesClient: ICredentialScopesClient;
  /** Logins by name: the saved logins, Add a login and Replace login (build-browser-connection-wizard). */
  credentialLoginsClient: ICredentialLoginsClient;
  /** Project connection links: which projects use a connection, with which login and data, and their approval (build-project-connections). */
  projectLinksClient: IProjectLinksClient;
  /** Email intake: a project's intakes and a mailbox connection's details and Test or Discover jobs (build-email-intake). */
  intakeClient: IIntakeClient;
  /** Agent Hub and Workflow Studio: the server's node type descriptors (`GET /api/v1/node-types`). */
  nodeTypeReferenceClient: INodeTypeReferenceClient;
  /** Write operations on runs (start, cancel, run again). Only the views that act on runs read this one (ISP). */
  runControlClient: IWorkflowRunControlClient;
  /** A run's per-node timeline: Studio's shared timeline read. */
  runTimelineClient: IRunTimelineReadClient;
  /** One step's input, output, attempts and LLM usage, read only when the step details drawer opens a step. */
  runStepDetailsClient: IRunStepDetailsClient;
  /** The run page's Steps tab: paged steps with totals and issues, and the full-payload routes. */
  runStepsClient: IRunStepsClient;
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
  /** Admin-only secret health (build-vault-secrets), for the Models page badge. */
  secretHealthClient: ISecretHealthClient;
  /** Agent Hub: the capability list (names, operations, read or write, availability), read-only (build-capabilities-17d). */
  capabilityTypesClient: ICapabilityTypesClient;
  /** The tenant's "Require a second person" approval rule (build-simple-approvals). */
  approvalSettingsClient: IApprovalSettingsClient;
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
    agentTemplateClient: new HttpAgentTemplateClient(),
    toolCatalogClient: new HttpToolCatalogClient(),
    tablePreviewClient: new HttpTablePreviewClient(),
    connectorCatalogClient: new HttpConnectorCatalogClient(),
    connectorOperationsClient: new HttpConnectorOperationsClient(),
    connectorDefinitionsClient: new HttpConnectorDefinitionsClient(),
    connectionsClient: new HttpConnectionsClient(),
    artifactClient: new HttpArtifactClient(),
    connectionWizardClient: new HttpConnectionWizardClient(),
    connectionDataClient: new HttpConnectionDataClient(),
    credentialScopesClient: new HttpCredentialScopesClient(),
    credentialLoginsClient: new HttpCredentialLoginsClient(),
    projectLinksClient: new HttpProjectLinksClient(),
    intakeClient: new HttpIntakeClient(),
    nodeTypeReferenceClient: new HttpNodeTypeReferenceClient(),
    runControlClient: runsClient,
    runTimelineClient: runsClient,
    runStepDetailsClient: new HttpRunStepDetailsClient(),
    runStepsClient: new HttpRunStepsClient(),
    workflowDefinitionClient: new HttpWorkflowDefinitionClient(),
    versionsClient: new HttpVersionsClient(),
    workflowLayoutClient: new HttpWorkflowLayoutClient(),
    releaseOverviewClient: new HttpReleaseOverviewClient(),
    promotionClient: new HttpPromotionClient(),
    triggersClient: new HttpTriggersClient(),
    llmSettingsClient: new HttpLlmSettingsClient(),
    usageClient: new HttpUsageClient(),
    secretHealthClient: new HttpSecretHealthClient(),
    capabilityTypesClient: new HttpCapabilityTypesClient(),
    approvalSettingsClient: new HttpApprovalSettingsClient(),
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
