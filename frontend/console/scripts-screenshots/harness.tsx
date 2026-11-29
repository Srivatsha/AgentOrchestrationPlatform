/**
 * File: harness.tsx
 * Dev-only screenshot harness (build-console-polish). Renders the real Console shell and real pages (Agent Hub agent and tool
 * editors, a connection page, the Dashboard) with the shared test fixtures as data, so before and after screenshots show the same
 * content. Query: `?screen=agent|agent-draft|tool|connection|dashboard|hub|release|run|project&theme=light|dark` (release, run and project
 * were added in part 2a, step 2, with mocked workflow, run and project data). It lives outside `src` and is never built
 * into the Console.
 */
import { useState } from 'react';
import { createRoot } from 'react-dom/client';
import { NodePropertyEditor } from '@/features/studio/components/PropertyEditor/NodePropertyEditor';
import { queueAddNodeType, queueReadNodeType } from '@/features/studio/domain/nodeTypes/queueStepNodeTypes';
import { terminalNodeType } from '@/features/studio/domain/nodeTypes/terminalNodeType';
import { RunsPage } from '@/features/runs/RunsPage';
import type { QueueItemDetail, QueueItemSummary, WorkQueueSummary } from '@/shared/api/IQueueClient';
import type { GraphNode } from '@/features/studio/domain/types';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@/shared/theme/fonts.css';
import '@/index.css';
import { AppShell } from '@/app/AppShell';
import { AgentHubPage } from '@/features/agent-hub/AgentHubPage';
import { DashboardPage } from '@/features/dashboard/DashboardPage';
import { WorkflowReleasePage } from '@/features/release/pages/WorkflowReleasePage';
import { RunDetailPage } from '@/features/runs/RunDetailPage';
import { ProjectsPage } from '@/features/projects/ProjectsPage';
import { FakeProjectClient, FakeQueueClient } from '@/shared/test/fakeClients';
import { VIZ_GRAPH, makeRun, makeStep, makeStepDetails, makeTimeline } from '@/shared/test/runFixtures';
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
  getProjectMetrics: async () => ({
    workflowCount: 6,
    assetCount: 12,
    runs: { completed: 41, failed: 3, successRatePercent: 93 },
    queueItems: { newCount: 4, inProgressCount: 2, successfulCount: 31, failedCount: 2, abandonedCount: 1 },
  }),
};

// Part 2a step 2: mocked data for the release, run and project pages.
const WORKFLOW = { workflowId: '5b1c0e5a-6f0e-4a4c-9a51-3a2f0f0a7c11', name: 'Invoice exception handling', description: null, projectId: 'p-1', projectName: 'Accounts payable', createdAtUtc: '2026-11-01T10:00:00Z' };
const versionRow = (n: number, over: object = {}) => ({ versionId: `v-${n}`, versionNumber: n, status: 'Draft', authorId: 'u-1', authorDisplayName: 'Alex Owner', createdAtUtc: '2026-11-10T10:00:00', environments: [], isHead: false, ...over });
const versionsClient = {
  listVersions: async () => [versionRow(4, { isHead: true }), versionRow(3, { status: 'Promoted', environments: ['Dev'] }), versionRow(2, { status: 'Promoted', environments: ['Staging'] })],
  getVersion: async (_w: string, id: string) => ({ version: versionRow(3, { versionId: id, status: 'Promoted' }), graph: VIZ_GRAPH }),
  getHead: async () => null,
  restoreVersion: async () => ({ version: versionRow(5, { isHead: true }), graph: VIZ_GRAPH }),
  getPromotionOverview: async () => ({
    environments: [
      { environment: 'Dev', versionId: 'v-3', versionNumber: 3, promotedAtUtc: '2026-11-12T09:00:00', requiresSeparateApprover: false },
      { environment: 'Staging', versionId: 'v-2', versionNumber: 2, promotedAtUtc: '2026-11-08T09:00:00', requiresSeparateApprover: true },
      { environment: 'Prod', versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover: true },
    ],
    history: [{ action: 'Promote', environment: 'Dev', fromVersionNumber: 2, toVersionNumber: 3, performedBy: 'u-2', performedByDisplayName: 'Sam Reviewer', performedAtUtc: '2026-11-12T09:00:00' }],
  }),
  getPromotionCheck: async () => ({ issues: [], credentialScopes: [] }),
};
const runDoneAt = new Date();
const harnessRun = makeRun({ runId: '0f420654-ddab-4ae9-b7af-233099a94048', status: 'Paused', workflowName: 'Invoice exception handling', workflowVersionNumber: 3, projectName: 'Accounts payable', trigger: 'Email inbox', startedAt: new Date(runDoneAt.getTime() - 185000), workflowVersionId: 'ver-1' });
/** A step that began `secondsAgo` seconds ago (and took a second if it finished), so durations read naturally. */
const recent = (id: string, state: 'Succeeded' | 'WaitingOnApproval', secondsAgo: number) =>
  makeStep(id, state, 0, { startedAt: new Date(Date.now() - secondsAgo * 1000).toISOString(), completedAt: state === 'Succeeded' ? new Date(Date.now() - (secondsAgo - 1) * 1000).toISOString() : null });
const harnessTimeline = makeTimeline({
  status: 'Paused',
  startedAt: new Date(runDoneAt.getTime() - 185000).toISOString(),
  nodes: [recent('intake', 'Succeeded', 180), recent('check', 'Succeeded', 120), recent('approve', 'WaitingOnApproval', 60)],
  approval: { approvalTaskId: 't-1', nodeId: 'approve', assigneeRule: 'role:Approver', slaDeadline: new Date(Date.now() + 3 * 3600_000).toISOString() } as never,
});
const projectClient = new FakeProjectClient([{ projectId: 'p-1', tenantId: 't', name: 'Accounts payable', description: 'Invoice exceptions and approvals for the finance team', statusCode: 'Active', createdBy: 'u', createdAt: '2026-10-02T10:00:00Z' }]);
const wide = {
  workflowDefinitionClient: { getWorkflow: async () => WORKFLOW, listWorkflows: async () => [WORKFLOW] },
  versionsClient,
  promotionClient: { promote: async () => ({ kind: 'done' }), rollback: async () => ({ kind: 'done' }) },
  triggersClient: { list: async () => [], createCron: async () => undefined, createWebhook: async () => undefined, setEnabled: async () => undefined },
  workflowRunReadClient: { listRuns: async () => ({ items: [], nextCursor: null }), getRunDetail: async () => harnessRun },
  runTimelineClient: { getTimeline: async () => harnessTimeline },
  runStepDetailsClient: { getStepDetails: async (_r: string, nodeId: string, visit: number) => makeStepDetails({ nodeId, visit }) },
  workflowLayoutClient: { load: async () => null, save: async () => undefined },
  runControlClient: { startRun: async () => undefined, cancelRun: async () => undefined, rerun: async () => ({ runId: 'r2' }) },
};

const clients = {
  projectClient: screen === 'project' ? projectClient : NO_PROJECTS,
  ...(['release', 'release-promotions', 'run', 'project'].includes(screen) ? wide : {}),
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
  release: `/release/workflows/${WORKFLOW.workflowId}`,
  'release-promotions': `/release/workflows/${WORKFLOW.workflowId}?tab=promotions`,
  run: '/runs/0f420654-ddab-4ae9-b7af-233099a94048',
  project: '/projects/p-1?tab=queues',
};

// Step 13 (queue dispatch) screens: `?screen=qd-add|qd-add-bulk|qd-read|qd-end|qd-queue|qd-item` (qd-queue and qd-item need the clicks shoot.mjs does).
const QD_PROJECT = 'p-1';
const qdQueue = (queueId: string, name: string, counts: Partial<WorkQueueSummary> = {}): WorkQueueSummary => ({ queueId, name, projectId: QD_PROJECT, maxRetries: 3, createdAt: '2026-11-01T00:00:00Z', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0, ...counts });
const QD_QUEUES = [
  qdQueue('11111111-1111-1111-1111-111111111111', 'Invoice processing', { newCount: 12, inProgressCount: 2, successfulCount: 318, failedCount: 9 }),
  qdQueue('22222222-2222-2222-2222-222222222222', 'Vendor updates', { newCount: 3, successfulCount: 41 }),
];
const QD_RUN_A = '7c1e0000-0000-4000-8000-000000000001';
const QD_RUN_B = '91ab0000-0000-4000-8000-000000000002';
const QD_RUN_C = '55d00000-0000-4000-8000-000000000003';
const qdItem = (over: Partial<QueueItemSummary>): QueueItemSummary => ({ itemId: 'i1', queueId: QD_QUEUES[0].queueId, statusName: 'Successful', priority: 0, reference: 'INV-10421', retryCount: 0, createdAt: '2026-11-28T14:00:00Z', startedAt: null, endedAt: '2026-11-28T14:02:00Z', exceptionMessage: null, ...over });
const qdItems: QueueItemSummary[] = [
  qdItem({ itemId: 'a', reference: 'INV-10421', batchId: 'March invoices', addedByRunId: QD_RUN_A, addedBy: { runId: QD_RUN_A, source: 'workflow' }, output: { outcome: 'Successful', result: { entryNumber: '4711', readBack: true } } }),
  qdItem({ itemId: 'b', reference: 'INV-10422', statusName: 'Failed', batchId: 'March invoices', category: 'Business', reasonCode: 'NO_PO', errorMessage: 'Invoice has no PO number', addedBy: { runId: null, source: 'console' } }),
  qdItem({ itemId: 'c', reference: 'INV-10423', statusName: 'Failed', batchId: 'March invoices', category: 'System', reasonCode: 'ERP_UNREACHABLE', errorMessage: 'The ERP could not be reached.', retryCount: 3, addedBy: { runId: QD_RUN_A, source: 'workflow' } }),
  qdItem({ itemId: 'd', reference: 'INV-10424', statusName: 'New', batchId: 'March invoices', endedAt: null, addedBy: { runId: null, source: 'email' } }),
  qdItem({ itemId: 'e', reference: 'INV-10425', statusName: 'Successful', batchId: 'March invoices', addedBy: { runId: QD_RUN_A, source: 'workflow' }, output: { outcome: 'Successful', result: { entryNumber: '4712', readBack: true } } }),
  qdItem({ itemId: 'f', reference: 'INV-10426', statusName: 'New', batchId: 'March invoices', endedAt: null, addedBy: { runId: QD_RUN_A, source: 'workflow' } }),
];
const qdDetail: QueueItemDetail = {
  item: qdItem({
    itemId: 'a', reference: 'INV-10421', batchId: 'March invoices', lastRunId: QD_RUN_B, addedBy: { runId: QD_RUN_A, source: 'workflow' }, retryCount: 1,
    inputMetadata: { v: 1, source: 'workflow', runId: QD_RUN_A, workflowVersionId: 'v3-id', step: 'Add invoices', batch: 'March invoices', row: 12, addedAt: '2026-11-28T14:00:12Z', fields: { vendor: 'Acme Industrial Supply', amount: 1250, invoiceNumber: 'INV-10421' } },
    attemptsSummary: { attempts: 2, waitSeconds: 100, handlingSeconds: 145, neededPerson: true },
    output: { v: 1, outcome: 'Successful', result: { entryNumber: '4711', readBack: true }, fields: { exceptionType: 'price' } },
  }),
  attempts: {
    summary: { attempts: 2, waitSeconds: 100, handlingSeconds: 145, neededPerson: true },
    attempts: [
      { n: 1, runId: QD_RUN_C, claimedAt: '2026-11-28T14:01:52Z', endedAt: '2026-11-28T14:02:12Z', outcome: 'Failed', category: 'System', reasonCode: 'ERP_UNREACHABLE', errorMessage: 'The ERP could not be reached.', lastStep: 'post_entry' },
      { n: 2, runId: QD_RUN_B, claimedAt: '2026-11-28T14:02:30Z', endedAt: '2026-11-28T14:04:35Z', outcome: 'Successful', lastStep: 'end_success', approvals: { count: 1, waitSeconds: 360 } },
    ],
  },
  content: { vendor: 'Acme Industrial Supply', invoiceNumber: 'INV-10421', amount: 1250, currency: 'USD', poNumber: 'PO-88231' },
};
const qdClient = new FakeQueueClient(QD_QUEUES, { page: 0, pageSize: 25, totalCount: qdItems.length, items: qdItems });
qdClient.detail = qdDetail;
const addProps = { QueueId: QD_QUEUES[0].queueId, Reference: '{{trigger.invoiceNumber}}' };
const qdNodes: Record<string, { def: never; node: GraphNode; queueTrigger?: boolean }> = {
  'qd-add': { def: queueAddNodeType as never, node: { nodeId: 'add1', nodeType: 'queue.add_item', properties: { ...addProps, Mode: 'single', Content: '{"vendor":"{{trigger.vendor}}","invoiceNumber":"{{trigger.invoiceNumber}}","amount":"{{trigger.amount}}"}', ReportingFields: JSON.stringify([{ name: 'vendor', value: '{{trigger.vendor}}', type: 'text' }, { name: 'amount', value: '{{trigger.amount}}', type: 'number' }, { name: 'dueDate', value: '{{trigger.dueDate}}', type: 'date' }]) } } },
  'qd-add-bulk': { def: queueAddNodeType as never, node: { nodeId: 'add1', nodeType: 'queue.add_item', properties: { ...addProps, Mode: 'bulk', Rows: '{{nodes.read_invoices.output.rows}}', OnDuplicate: 'skip', MaxRows: '500', Content: '{"vendor":"{{row.Vendor}}","invoiceNumber":"{{row.Invoice_Number}}","amount":"{{row.Amount}}"}', ReportingFields: JSON.stringify([{ name: 'vendor', value: '{{row.Vendor}}', type: 'text' }, { name: 'amount', value: '{{row.Amount}}', type: 'number' }]) } } },
  'qd-read': { def: queueReadNodeType as never, node: { nodeId: 'read1', nodeType: 'queue.read_items', properties: { QueueId: QD_QUEUES[0].queueId, Status: 'Failed', BatchId: 'March invoices', SinceHours: '24', MaxItems: '200', IfMoreItems: 'takeFirst', IncludeContent: 'false' } } },
  'qd-end': { def: terminalNodeType as never, queueTrigger: true, node: { nodeId: 'end1', nodeType: 'terminal', properties: { Outcome: 'Failed', ReasonCode: 'TOTAL_MISMATCH', ErrorMessage: 'Invoice total does not match the purchase order', Result: '{"entryNumber":"{{nodes.post_entry.output.entryNumber}}","readBack":"{{nodes.post_entry.output.readBack}}"}', ReportingFields: JSON.stringify([{ name: 'exceptionType', value: 'total mismatch', type: 'text' }]) } } },
};

/** Renders the real property editor of a step, in the width of Studio's properties panel. */
function QdStep({ id }: { id: string }) {
  const s = qdNodes[id];
  const [node, setNode] = useState(s.node);
  return (
    <div className="p-6">
      <div style={{ width: 440 }} className="rounded-md border border-line bg-surface p-4">
        <NodePropertyEditor
          node={node} definition={s.def} isStart={false} projectId={QD_PROJECT} hasQueueTrigger={s.queueTrigger} queueClient={qdClient}
          onPropertyChange={(k, v) => setNode({ ...node, properties: { ...node.properties, [k]: v } })}
          onDisplayNameChange={() => {}} onSetAsStart={() => {}} onDelete={() => {}}
        />
      </div>
    </div>
  );
}

if (screen.startsWith('qd-')) {
  const qdClients = { projectClient: new FakeProjectClient([{ projectId: QD_PROJECT, tenantId: 't', name: 'Accounts payable', description: '', statusCode: 'Active', createdBy: 'u', createdAt: '2026-10-02T10:00:00Z' }]), queueClient: qdClient } as never;
  createRoot(document.getElementById('root')!).render(
    <AuthContextTestHarness session={SESSION} permissions={ALL_CODES} names={{ tenantName: 'Dev Tenant', userDisplayName: 'Alex Owner' }}>
      <ClientProvider clients={qdClients}>
        <TenantProvider>
          <MemoryRouter initialEntries={[`/runs?tab=queues&projectId=${QD_PROJECT}`]}>
            <Routes>
              <Route path="/" element={<AppShell />}>
                <Route path="runs" element={screen in qdNodes ? <QdStep id={screen} /> : <RunsPage />} />
              </Route>
            </Routes>
          </MemoryRouter>
        </TenantProvider>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
} else createRoot(document.getElementById('root')!).render(
  <AuthContextTestHarness session={SESSION} permissions={ALL_CODES} names={{ tenantName: 'Dev Tenant', userDisplayName: 'Alex Owner' }}>
    <ClientProvider clients={clients}>
      <TenantProvider>
        <MemoryRouter initialEntries={[urls[screen] ?? urls.agent]}>
          <Routes>
            <Route path="/" element={<AppShell />}>
              <Route path="dashboard" element={<DashboardPage />} />
              <Route path="agent-hub" element={<AgentHubPage />} />
              <Route path="release/workflows/:workflowId" element={<WorkflowReleasePage />} />
              <Route path="runs/:runId" element={<RunDetailPage />} />
              <Route path="projects/:projectId?" element={<ProjectsPage />} />
            </Route>
          </Routes>
        </MemoryRouter>
      </TenantProvider>
    </ClientProvider>
  </AuthContextTestHarness>,
);
