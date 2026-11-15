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
import { AuthContextTestHarness } from '../auth/testHarness';
import { ClientProvider, type Clients } from '../clients/ClientProvider';
import type { AgentSummary, AgentToolCallSettings, AgentVersionDefinition, IAgentAuthoringClient } from '../api/IAgentCatalogClient';
import type { IConnectorCatalogClient } from '../api/IConnectorCatalogClient';
import type { IProjectClient } from '../api/IProjectClient';
import type { IToolCatalogClient, ToolSummary, ToolVersionDefinition } from '../api/IToolCatalogClient';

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
    getAgentDetail: vi.fn().mockResolvedValue(detail),
    createAgent: vi.fn().mockResolvedValue({ agentId: AGENT_ID }),
    saveAgentDraft: vi.fn().mockResolvedValue({ agentVersionId: AGENT_V2 }),
    publishAgentVersion: vi.fn().mockResolvedValue(undefined),
    archiveAgent: vi.fn().mockResolvedValue(undefined),
    getAgentUsage: vi.fn().mockResolvedValue([]),
    ...over,
  } as IAgentAuthoringClient & { [K in keyof IAgentAuthoringClient]: Mock };
}

/** A fake tool client: every method a `vi.fn` with a sensible default answer. */
export function fakeToolClient(over: Partial<IToolCatalogClient> = {}): IToolCatalogClient & { [K in keyof IToolCatalogClient]: Mock } {
  return {
    listTools: vi.fn().mockResolvedValue([TOOL_SUMMARY]),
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

/** A project client that lists no projects (the project dropdown renders nothing). */
export const NO_PROJECTS: IProjectClient = { listProjects: async () => [] } as unknown as IProjectClient;

/**
 * Mounts a component under a router, a permission set and the given clients.
 * @param ui The element to render.
 * @param options Permission codes (default none), initial URL, and the clients to inject.
 * @returns The render result.
 */
export function renderHub(ui: ReactElement, options: { codes?: readonly string[]; url?: string; clients?: Partial<Clients> } = {}) {
  return render(
    <MemoryRouter initialEntries={[options.url ?? '/agent-hub']}>
      <AuthContextTestHarness session={null} permissions={options.codes ?? []}>
        <ClientProvider clients={{ projectClient: NO_PROJECTS, ...options.clients }}>{ui}</ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}
