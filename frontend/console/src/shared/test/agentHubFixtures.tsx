/**
 * File: agentHubFixtures.tsx
 * Added 2026-11-13 (build-library-console). Test-only fixtures and fake clients for the Agent Hub tests: sample agents,
 * tools and versions, a factory per narrow client interface (every method a `vi.fn`, overridable), and one
 * `renderHub` helper that mounts a component under a router, a permission set and the injected clients. Component
 * tests mock these client INTERFACES, never the network.
 */
import type { ReactElement } from 'react';
import { MemoryRouter } from 'react-router-dom';
import { vi, type Mock } from 'vitest';
import { render } from '@testing-library/react';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ClientProvider, type Clients } from '@/shared/api/ClientProvider';
import type { AgentKind, AgentSummary, AgentToolCallSettings, AgentVersionDefinition, IAgentAuthoringClient } from '@/shared/api/IAgentCatalogClient';
import type { IConnectorCatalogClient } from '@/shared/api/IConnectorCatalogClient';
import type { ConnectorOperation, ConnectorSummary, IConnectorOperationsClient } from '@/shared/api/IConnectorOperationsClient';
import type { INodeTypeReferenceClient, NodeTypeDescriptor } from '@/shared/api/INodeTypeReferenceClient';
import serverNodeTypes from '@/features/studio/nodeTypes.server.json';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IToolCatalogClient, ToolSummary, ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';
import { fakeApprovalSettingsClient } from './fakeApprovalSettingsClient';

export const AGENT_ID = '11111111-1111-1111-1111-111111111111';
export const AGENT_V1 = '22222222-2222-2222-2222-222222222221';
export const AGENT_V2 = '22222222-2222-2222-2222-222222222222';
export const TOOL_ID = '33333333-3333-3333-3333-333333333333';
export const TOOL_V1 = '44444444-4444-4444-4444-444444444441';
export const TOOL_V2 = '44444444-4444-4444-4444-444444444442';

/** A published agent with a draft in progress. */
export const AGENT_SUMMARY: AgentSummary = {
  agentId: AGENT_ID,
  projectId: null,
  name: 'Triage agent',
  description: 'Sorts incoming tickets',
  ownerUserId: 'u1',
  ownerDisplayName: 'Alex Owner',
  projectName: 'Support',
  createdAt: '2026-11-01T00:00:00Z',
  latestVersionNumber: 2,
  draftVersionId: AGENT_V2,
  latestPublishedVersionId: AGENT_V1,
  latestPublishedVersionNumber: 1,
  archivedAt: null,
  isArchived: false,
};

/** Builds an agent version with defaults. */
export function agentVersion(over: Partial<AgentVersionDefinition> = {}): AgentVersionDefinition {
  return {
    agentVersionId: AGENT_V1,
    agentId: AGENT_ID,
    agentName: 'Triage agent',
    projectId: null,
    versionNumber: 1,
    status: 'Published',
    systemInstructions: 'Be brief.\nAnswer in English.',
    modelAlias: 'standard',
    maxIterations: 10,
    maxContextTokens: 8000,
    authoredBy: 'u1',
    publishedBy: 'u2',
    createdAt: '2026-11-01T00:00:00Z',
    publishedAt: '2026-11-02T00:00:00Z',
    toolVersionIds: [TOOL_V1],
    rowVersion: '00000000000000A1',
    isArchived: false,
    maxToolCallsPerResponse: 8,
    maxToolCallsPerNode: 32,
    ...over,
  };
}

/** The tenant maximum a tenant administrator may read. */
export const TENANT_MAX: AgentToolCallSettings = {
  maxToolCallsPerResponse: 6,
  maxToolCallsPerNode: 40,
  isPlatformDefault: false,
  platformDefaultMaxToolCallsPerResponse: 8,
  platformDefaultMaxToolCallsPerNode: 32,
  updatedAt: null,
  updatedByUserId: null,
};

/** The kinds as the server lists them today: one available, two planned (sample data; the kind filter and kind choice stay hidden while only one is available). */
export const AGENT_KINDS_ALL: AgentKind[] = [
  { code: 'Reasoning', shortLabel: 'AI', label: 'In-house AI agent', description: 'Thinks with a model, may use tools.', isAvailable: true, sortOrder: 1 },
  { code: 'Deterministic', shortLabel: 'Rules', label: 'Rule-based agent', description: 'Follows fixed rules.', isAvailable: false, sortOrder: 2 },
  { code: 'External', shortLabel: 'External', label: 'Outside agent', description: 'Runs elsewhere.', isAvailable: false, sortOrder: 3 },
];

/** A published tool with no draft. */
export const TOOL_SUMMARY: ToolSummary = {
  toolId: TOOL_ID,
  projectId: null,
  name: 'lookup_order',
  description: 'Looks up an order',
  createdAt: '2026-11-01T00:00:00Z',
  latestVersionNumber: 1,
  draftVersionId: null,
  latestPublishedVersionId: TOOL_V1,
  latestPublishedVersionNumber: 1,
  projectName: 'Support',
  archivedAt: null,
  isArchived: false,
};

/** Builds a tool version with defaults. The credential fields hold names only. */
export function toolVersion(over: Partial<ToolVersionDefinition> = {}): ToolVersionDefinition {
  return {
    toolVersionId: TOOL_V1,
    toolId: TOOL_ID,
    projectId: null,
    toolName: 'lookup_order',
    toolDescription: 'Looks up an order',
    versionNumber: 1,
    status: 'Published',
    connectorType: 'HttpApi',
    operationConfigJson: '{}',
    inputSchemaJson: '{"type":"object","properties":{}}',
    sideEffect: 'ReadOnly',
    credentialTargetType: null,
    credentialScopeName: null,
    authoredBy: 'u1',
    publishedBy: 'u2',
    createdAt: '2026-11-01T00:00:00Z',
    publishedAt: '2026-11-02T00:00:00Z',
    rowVersion: '00000000000000B1',
    isArchived: false,
    ...over,
  };
}

/** A fake agent client: every method a `vi.fn` with a sensible default answer. */
export function fakeAgentClient(over: Partial<IAgentAuthoringClient> = {}): IAgentAuthoringClient & { [K in keyof IAgentAuthoringClient]: Mock } {
  const detail = { agent: AGENT_SUMMARY, versions: [agentVersion(), agentVersion({ agentVersionId: AGENT_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, rowVersion: '00000000000000A2', systemInstructions: 'Be brief.\nAnswer in French.' })] };
  return {
    listAgents: vi.fn().mockResolvedValue([AGENT_SUMMARY]),
    getAgent: vi.fn().mockResolvedValue(detail),
    getToolCallSettings: vi.fn().mockResolvedValue(TENANT_MAX),
    listAgentSummaries: vi.fn().mockResolvedValue([AGENT_SUMMARY]),
    listAgentSummariesPage: vi.fn().mockResolvedValue({ items: [AGENT_SUMMARY], totalCount: 1 }),
    getAgentDetail: vi.fn().mockResolvedValue(detail),
    createAgent: vi.fn().mockResolvedValue({ agentId: AGENT_ID }),
    saveAgentDraft: vi.fn().mockResolvedValue({ agentVersionId: AGENT_V2 }),
    publishAgentVersion: vi.fn().mockResolvedValue({ warnings: [] }),
    archiveAgent: vi.fn().mockResolvedValue(undefined),
    renameAgent: vi.fn().mockResolvedValue({ agent: AGENT_SUMMARY, versions: [] }),
    getAgentUsage: vi.fn().mockResolvedValue([]),
    getVersionDelegates: vi.fn().mockResolvedValue([]),
    listAgentKinds: vi.fn().mockResolvedValue(AGENT_KINDS_ALL),
    listCallableAgents: vi.fn().mockResolvedValue([]),
    addDelegate: vi.fn().mockResolvedValue([]),
    removeDelegate: vi.fn().mockResolvedValue(undefined),
    setDelegationDepth: vi.fn().mockResolvedValue({ ...TENANT_MAX, maxDelegationDepth: 3 }),
    ...over,
  } as IAgentAuthoringClient & { [K in keyof IAgentAuthoringClient]: Mock };
}

/** A fake tool client: every method a `vi.fn` with a sensible default answer. */
export function fakeToolClient(over: Partial<IToolCatalogClient> = {}): IToolCatalogClient & { [K in keyof IToolCatalogClient]: Mock } {
  return {
    listTools: vi.fn().mockResolvedValue([TOOL_SUMMARY]),
    listToolsPage: vi.fn().mockResolvedValue({ items: [TOOL_SUMMARY], totalCount: 1 }),
    getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [toolVersion()] }),
    getToolVersion: vi.fn().mockResolvedValue(toolVersion()),
    createTool: vi.fn().mockResolvedValue({ toolId: TOOL_ID }),
    saveToolDraft: vi.fn().mockResolvedValue({ toolVersionId: TOOL_V2 }),
    publishToolVersion: vi.fn().mockResolvedValue(undefined),
    archiveTool: vi.fn().mockResolvedValue(undefined),
    unarchiveTool: vi.fn().mockResolvedValue(undefined),
    getToolUsage: vi.fn().mockResolvedValue([]),
    ...over,
  } as IToolCatalogClient & { [K in keyof IToolCatalogClient]: Mock };
}

/** A fake connector client. */
export function fakeConnectorClient(over: Partial<IConnectorCatalogClient> = {}): IConnectorCatalogClient & { listConnectors: Mock } {
  return {
    listConnectors: vi.fn().mockResolvedValue([{ connectorType: 'HttpApi', displayName: 'Generic HTTP/REST API', version: '1.0.0', capabilities: ['Screenshot'] }]),
    ...over,
  } as IConnectorCatalogClient & { listConnectors: Mock };
}

/** Two connectors as the operations catalog reports them: one with a runtime, one described only. */
export const CONNECTOR_SUMMARIES: ConnectorSummary[] = [
  { connectorType: 'HttpApi', displayName: 'Generic HTTP/REST API', version: '1.0.0', platformFeatures: ['Screenshot'], totalOperations: 1, availableOperations: 1, plannedOperations: 0, engineType: 'HttpApi', source: 'Builtin' },
  { connectorType: 'BrowserAutomation', displayName: 'Browser Automation', version: '1.0.0', platformFeatures: ['FileUpload', 'ScreenRecording', 'Screenshot'], totalOperations: 3, availableOperations: 0, plannedOperations: 3, engineType: 'Browser', source: 'Migration' },
];

/** The HttpApi `request` operation, Available, with the platform-only config keyword in its input schema. */
export const OP_REQUEST: ConnectorOperation = {
  connectorType: 'HttpApi',
  operationKey: 'request',
  displayName: 'HTTP request',
  category: 'Requests',
  description: 'Sends one HTTP request.',
  inputSchemaJson: '{"type":"object","additionalProperties":true,"x-operationConfigSchema":{"type":"object","required":["method","url"],"properties":{"method":{"type":"string","enum":["GET","POST"]},"url":{"type":"string","description":"Absolute http or https URL."}}}}',
  outputSchemaJson: '{"type":"object","properties":{"statusCode":{"type":"integer"}}}',
  sideEffect: 'Write',
  credentialScopeHint: null,
  risk: 'Normal',
  status: 'Available',
  minConnectorVersion: '1.0.0',
};

/** Browser `navigate_to_url`, Planned and Read only (no "Changes data" note). */
export const OP_NAVIGATE: ConnectorOperation = {
  connectorType: 'BrowserAutomation',
  operationKey: 'navigate_to_url',
  displayName: 'Navigate to URL',
  category: 'Navigation',
  description: 'Opens a URL in the browser.',
  inputSchemaJson: '{"type":"object","properties":{"url":{"type":"string"}}}',
  outputSchemaJson: '{"type":"object","properties":{}}',
  sideEffect: 'Read',
  credentialScopeHint: null,
  risk: 'Normal',
  status: 'Planned',
  minConnectorVersion: '1.0.0',
};

/** Browser `click`, Planned. */
export const OP_CLICK: ConnectorOperation = {
  connectorType: 'BrowserAutomation',
  operationKey: 'click',
  displayName: 'Click',
  category: 'Element interaction',
  description: 'Clicks an element on the page.',
  inputSchemaJson: '{"type":"object","properties":{"clickType":{"type":"string"}}}',
  outputSchemaJson: '{"type":"object","properties":{}}',
  sideEffect: 'Write',
  credentialScopeHint: null,
  risk: 'Normal',
  status: 'Planned',
  minConnectorVersion: '1.0.0',
};

/** Browser `type_into`, Planned: text is a literal OR a credential scope reference, never a literal secret. */
export const OP_TYPE_INTO: ConnectorOperation = {
  connectorType: 'BrowserAutomation',
  operationKey: 'type_into',
  displayName: 'Type into',
  category: 'Element interaction',
  description: 'Types text into an input element.',
  inputSchemaJson:
    '{"type":"object","properties":{"text":{"type":"string","description":"Literal, non-secret text to type."},"secureTextRef":{"type":"object","required":["credentialScope"],"properties":{"credentialScope":{"type":"string","description":"Name of the credential scope holding the secret text."}}}}}',
  outputSchemaJson: '{"type":"object","properties":{}}',
  sideEffect: 'Write',
  credentialScopeHint: 'browser-login',
  risk: 'Normal',
  status: 'Planned',
  minConnectorVersion: '1.0.0',
};

/** Browser `inject_javascript`, Planned and High risk. */
export const OP_INJECT: ConnectorOperation = {
  connectorType: 'BrowserAutomation',
  operationKey: 'inject_javascript',
  displayName: 'Inject JavaScript',
  category: 'Browser session',
  description: 'Runs a script in the page.',
  inputSchemaJson: '{"type":"object","properties":{"script":{"type":"string"}}}',
  outputSchemaJson: '{"type":"object","properties":{}}',
  sideEffect: 'Write',
  credentialScopeHint: null,
  risk: 'High',
  status: 'Planned',
  minConnectorVersion: '1.0.0',
};

/** The operations of each fake connector. */
export const OPERATIONS_BY_CONNECTOR: Record<string, ConnectorOperation[]> = {
  HttpApi: [OP_REQUEST],
  BrowserAutomation: [OP_CLICK, OP_TYPE_INTO, OP_INJECT],
};

/** A fake operations client: every method a `vi.fn` answering from the sample catalog. */
export function fakeOperationsClient(over: Partial<IConnectorOperationsClient> = {}): IConnectorOperationsClient & { [K in keyof IConnectorOperationsClient]: Mock } {
  return {
    listConnectorSummaries: vi.fn().mockResolvedValue(CONNECTOR_SUMMARIES),
    listOperations: vi.fn().mockImplementation(async (type: string) => OPERATIONS_BY_CONNECTOR[type] ?? []),
    ...over,
  } as IConnectorOperationsClient & { [K in keyof IConnectorOperationsClient]: Mock };
}

/** A fake node type reference client answering with the committed server descriptor fixture. */
export function fakeNodeTypeClient(over: Partial<INodeTypeReferenceClient> = {}): INodeTypeReferenceClient & { listNodeTypes: Mock } {
  return { listNodeTypes: vi.fn().mockResolvedValue(serverNodeTypes as unknown as NodeTypeDescriptor[]), ...over } as INodeTypeReferenceClient & { listNodeTypes: Mock };
}

/** A project client that lists no projects (the project dropdown renders nothing). */
export const NO_PROJECTS: IProjectClient = { listProjects: async () => [] } as unknown as IProjectClient;

/**
 * Mounts a component under a router, a permission set and the given clients.
 * @param ui The element to render.
 * @param options Permission codes (default none), initial URL, and the clients to inject.
 * @returns The render result.
 */
export function renderHub(ui: ReactElement, options: { codes?: readonly string[]; url?: string; clients?: Partial<Clients>; userId?: string } = {}) {
  // build-simple-approvals: a signed-in caller when a test names one; every hub page reads the approval rule, so a quiet default (rule on) keeps tests off the network.
  const session = options.userId ? { userId: options.userId, tenantId: 't1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') } : null;
  return render(
    <MemoryRouter initialEntries={[options.url ?? '/agent-hub']}>
      <AuthContextTestHarness session={session} permissions={options.codes ?? []}>
        <ClientProvider clients={{ projectClient: NO_PROJECTS, connectorOperationsClient: fakeOperationsClient(), nodeTypeReferenceClient: fakeNodeTypeClient(), approvalSettingsClient: fakeApprovalSettingsClient(), ...options.clients }}>{ui}</ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}
