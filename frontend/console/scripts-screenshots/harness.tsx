/**
 * File: harness.tsx
 * Dev-only screenshot harness (build-console-polish). Renders the real Console shell and real pages (Agent Hub agent and tool
 * editors, a connection page, the Dashboard) with the shared test fixtures as data, so before and after screenshots show the same
 * content. Query: `?screen=agent|agent-draft|tool|connection|dashboard|hub&theme=light|dark`. It lives outside `src` and is never built
 * into the Console.
 */
import { createRoot } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@/shared/theme/fonts.css';
import '@/index.css';
import { AppShell } from '@/app/AppShell';
import { AgentHubPage } from '@/features/agent-hub/AgentHubPage';
import { DashboardPage } from '@/features/dashboard/DashboardPage';
import { AuthContextTestHarness, ALL_CODES } from '@/features/auth/testHarness';
import { TenantProvider } from '@/features/auth/TenantContext';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AGENT_ID, AGENT_SUMMARY, AGENT_V1, AGENT_V2, NO_PROJECTS, TOOL_ID, agentVersion, fakeAgentClient, fakeConnectorClient, fakeNodeTypeClient, fakeOperationsClient, fakeToolClient, toolVersion, TOOL_SUMMARY } from '@/shared/test/agentHubFixtures';
import { CONN_ID, fakeArtifactClient, fakeConnectionsClient, fakeDefinitionsClient } from '@/shared/test/connectorFrameworkFixtures';
import { fakeScopesClient, fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import classifier from '../../../src/AgentCatalog/AgentPlatform.AgentCatalog.Application/Templates/Definitions/classifier-router.template.json';

const params = new URLSearchParams(window.location.search);
const screen = params.get('screen') ?? 'agent';
document.documentElement.dataset.theme = params.get('theme') === 'dark' ? 'dark' : 'light';

const SESSION = { userId: '11111111-1111-1111-1111-111111111111', tenantId: '22222222-2222-2222-2222-222222222222', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** An agent built from the classifier-router template: one published version, and (for agent-draft) a draft behind it. */
const published = agentVersion({
  agentName: 'Test',
  systemInstructions: classifier.instructions,
  modelAlias: null,
  toolVersionIds: [],
  maxIterations: classifier.limits.maxIterations,
  maxContextTokens: classifier.limits.maxContextTokens,
  maxToolCallsPerResponse: classifier.limits.maxToolCallsPerResponse,
  maxToolCallsPerNode: classifier.limits.maxToolCallsPerNode,
  inputSchemaJson: JSON.stringify(classifier.inputSchema, null, 2),
  outputSchemaJson: JSON.stringify(classifier.outputSchema, null, 2),
});
const draft = agentVersion({ ...published, agentVersionId: AGENT_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, rowVersion: '00000000000000A2' });
const versions = screen === 'agent-draft' ? [published, draft] : [published];
const agentSummary = { ...AGENT_SUMMARY, name: 'Test', description: 'Sorts items into categories', latestVersionNumber: versions.length, draftVersionId: screen === 'agent-draft' ? AGENT_V2 : null, latestPublishedVersionId: AGENT_V1 };
const detail = { agent: agentSummary, versions };

const agentClient = fakeAgentClient({ getAgentDetail: async () => detail, getAgent: async () => detail } as never);
const dashboardClient = {
  getSummary: async () => ({
    runs: { queued: 1, running: 2, paused: 3, completed: 41, failed: 5, cancelled: 0, successRatePercent: 89 },
    approvals: { pendingCount: 3, breachedCount: 1, medianResolutionMinutes: 12 },
    queues: { newCount: 4, inProgressCount: 2, successfulCount: 31, failedCount: 2, abandonedCount: 1, averageProcessingSeconds: 200 },
    cost: { totalCostUsd: 14.5, totalPromptTokens: 120000, totalCompletionTokens: 30000, callCount: 190 },
    agentActivity: { activeSessionCount: 6, totalSessionCountInWindow: 10 },
  }),
  getProjectMetrics: async () => ({}),
};

const clients = {
  projectClient: NO_PROJECTS,
  agentAuthoringClient: agentClient,
  agentCatalogClient: agentClient,
  toolCatalogClient: fakeToolClient({
    listTools: async () => [TOOL_SUMMARY],
    getTool: async () => ({ tool: { ...TOOL_SUMMARY, draftVersionId: null }, versions: [toolVersion()] }),
  } as never),
  connectorCatalogClient: fakeConnectorClient(),
  connectorOperationsClient: fakeOperationsClient(),
  nodeTypeReferenceClient: fakeNodeTypeClient(),
  connectorDefinitionsClient: fakeDefinitionsClient(),
  connectionsClient: fakeConnectionsClient(),
  artifactClient: fakeArtifactClient(),
  connectionWizardClient: fakeWizardClient(),
  credentialScopesClient: fakeScopesClient(),
  dashboardClient,
} as never;

const urls: Record<string, string> = {
  agent: `/agent-hub?tab=agents&agent=${AGENT_ID}`,
  'agent-draft': `/agent-hub?tab=agents&agent=${AGENT_ID}`,
  tool: `/agent-hub?tab=tools&tool=${TOOL_ID}`,
  connection: `/agent-hub?tab=connectors&section=connections&connection=${CONN_ID}`,
  dashboard: '/dashboard',
  hub: '/agent-hub?tab=agents',
};

createRoot(document.getElementById('root')!).render(
  <AuthContextTestHarness session={SESSION} permissions={ALL_CODES} names={{ tenantName: 'Dev Tenant', userDisplayName: 'Alex Owner' }}>
    <ClientProvider clients={clients}>
      <TenantProvider>
        <MemoryRouter initialEntries={[urls[screen] ?? urls.agent]}>
          <Routes>
            <Route path="/" element={<AppShell />}>
              <Route path="dashboard" element={<DashboardPage />} />
              <Route path="agent-hub" element={<AgentHubPage />} />
            </Route>
          </Routes>
        </MemoryRouter>
      </TenantProvider>
    </ClientProvider>
  </AuthContextTestHarness>,
);
