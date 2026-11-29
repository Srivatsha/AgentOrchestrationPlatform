// File: WorkflowStudioChatPanel.failClosed.test.tsx
// Added 2026-11-29 (review cycle 1 of build-capability-catalog-and-assistant, 17e). Panel-level proof, through the real loader over fake clients typed
// against the real DTOs, that the assistant fails closed and resolves exactly: with no project, a failed list or a hanging list, any queue the model
// names (by name or by id) is refused and left empty, never set raw; two same-name queues are refused as ambiguous; a foreign id is refused;
// and a good name puts EXACTLY the project's queue id on the applied node (read from the onApplyBatch payload). It also pins the sendTurn
// call shape (the old 4/5-argument forms when there is no context, the 6-argument form with a null workflow id when there is).

import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { AgentSummary } from '@/shared/api/IAgentCatalogClient';
import type { WorkQueueSummary } from '@/shared/api/IQueueClient';
import type { ChatSessionDetail, IChatSessionsClient } from '../../api/chatSessionsClient';
import type { IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import type { GraphAction } from '../../state/graphHistoryReducer';
import type { ProjectContextClients } from './projectContextLoader';
import { WorkflowStudioChatPanel } from './WorkflowStudioChatPanel';

const WF = '11111111-1111-1111-1111-111111111111';
const PROJECT = '55555555-5555-4555-8555-555555555555';
const OTHER_PROJECT = '66666666-6666-4666-8666-666666666666';
const OWN_QUEUE_ID = '77777777-7777-4777-8777-777777777777';
const SECOND_QUEUE_ID = '88888888-8888-4888-8888-888888888888';
const FOREIGN_QUEUE_ID = '99999999-9999-4999-8999-999999999999';

afterEach(() => vi.useRealTimers());

const nodeTypes: NodeTypeRegistry = new Map<string, INodeTypeDefinition>([
  ['queue.add_item', { typeId: 'queue.add_item', category: 'action', displayName: 'Add to work queue', getPropertySchema: () => ({}), validate: () => [] }],
]);
const graph: WorkflowGraph = { startNodeId: 'start', nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} }], edges: [] };

/** A queue row. */
function queue(name: string, projectId: string | null, queueId: string): WorkQueueSummary {
  return { queueId, name, projectId, maxRetries: 3, createdAt: '2026-01-01T00:00:00Z', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 };
}

/** An agent row, so a context exists even when the queue list is the one that failed. */
const extractor: AgentSummary = {
  agentId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', projectId: PROJECT, name: 'Extractor', description: null, latestPublishedVersionNumber: 2,
  ownerUserId: 'u', ownerDisplayName: null, projectName: null, createdAt: '2026-01-01T00:00:00Z', latestVersionNumber: 2, draftVersionId: null,
  latestPublishedVersionId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', archivedAt: null, isArchived: false,
};

/** Reply adding an "Add to work queue" step with the given QueueId, wired from start. */
function replyNaming(queueValue: string): string {
  return (
    'Adding it.\n```workflow-operations\n' +
    JSON.stringify([
      { op: 'add_node', nodeId: 'enqueue', nodeType: 'queue.add_item', displayName: 'Queue it', properties: { QueueId: queueValue } },
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'enqueue', conditionType: 'Always' },
    ]) +
    '\n```'
  );
}

/** Context clients with the given queue loader and agents. */
function contextClients(listQueues: () => Promise<WorkQueueSummary[]>, agents: AgentSummary[] = [extractor]): ProjectContextClients {
  return {
    queues: { listQueues },
    agents: { listAgents: async () => agents },
    tools: { listTools: async () => [] },
    links: { listForProject: async () => [] },
    assets: { listAssets: async () => [] },
  };
}

interface SetupOptions { projectId?: string | null; workflowId?: string }

function setup(reply: string, clients: ProjectContextClients, options: SetupOptions = {}) {
  const projectId = options.projectId === undefined ? PROJECT : options.projectId;
  const sessionsClient: IChatSessionsClient = {
    listSessions: vi.fn(async () => []),
    createSession: vi.fn(async () => ({ sessionId: 's1' })),
    getSession: vi.fn(async () => ({ sessionId: 's1', title: 's1', projectId, workflowId: WF, ownerUserId: 'u', isOwner: true, messages: [], sharedWithUserIds: [] }) as ChatSessionDetail),
    shareSession: vi.fn(async () => undefined),
    revokeShare: vi.fn(async () => undefined),
  };
  const client: IWorkflowStudioChatClient = { sendTurn: vi.fn(async () => ({ kind: 'replied' as const, content: reply })) };
  const onApplyBatch = vi.fn<(actions: readonly GraphAction[]) => void>();
  render(
    <WorkflowStudioChatPanel
      client={client}
      graphJson="{}"
      graph={graph}
      nodeTypes={nodeTypes}
      onApplyBatch={onApplyBatch}
      workflowId={options.workflowId ?? WF}
      projectId={projectId}
      currentUserId="u"
      sessionsClient={sessionsClient}
      projectClient={{ listMembers: async () => [] } as never}
      contextClients={clients}
    />,
  );
  return { client, onApplyBatch, sendTurn: client.sendTurn as ReturnType<typeof vi.fn> };
}

async function sendText(user: ReturnType<typeof userEvent.setup>, text: string): Promise<void> {
  await user.type(await screen.findByLabelText('Message the AI assistant'), text);
  await user.click(screen.getByRole('button', { name: 'Send' }));
}

/** Applies the proposal and returns the added queue node's properties, parsed from the payload handed to onApplyBatch. */
async function applyAndReadNode(user: ReturnType<typeof userEvent.setup>, onApplyBatch: ReturnType<typeof setup>['onApplyBatch']): Promise<{ raw: string; properties: Record<string, string> }> {
  const card = await screen.findByTestId('ai-edit-preview');
  await user.click(within(card).getByRole('button', { name: 'Apply all' }));
  const actions = onApplyBatch.mock.calls[0][0];
  const added = actions.find((a): a is Extract<GraphAction, { type: 'ADD_NODE' }> => a.type === 'ADD_NODE');
  expect(added).toBeDefined();
  return { raw: JSON.stringify(actions), properties: added!.node.properties };
}

describe('WorkflowStudioChatPanel fails closed', () => {
  it('with no project, a foreign queue id the model writes is refused and never set', async () => {
    const user = userEvent.setup();
    const { onApplyBatch, sendTurn } = setup(replyNaming(FOREIGN_QUEUE_ID), contextClients(async () => []), { projectId: null });
    await sendText(user, 'add to a queue');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(within(card).getByTestId('ai-edit-reference-notes')).toHaveTextContent("doesn't belong to this project");
    expect(card.textContent).not.toContain(FOREIGN_QUEUE_ID);

    const { raw, properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBeUndefined();
    expect(raw).not.toContain(FOREIGN_QUEUE_ID);
    // No project means no context: the call has the 5-argument form with the workflow id.
    expect(sendTurn.mock.calls[0]).toHaveLength(5);
  });

  it('with no project, a queue name the model proposes is refused too', async () => {
    const user = userEvent.setup();
    const { onApplyBatch } = setup(replyNaming('Invoices'), contextClients(async () => [queue('Invoices', PROJECT, OWN_QUEUE_ID)]), { projectId: null });
    await sendText(user, 'add to invoices');
    const { properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBeUndefined();
  });

  it('when the queue list throws, a queue name the model proposes is dropped with a note, and the turn is still sent', async () => {
    const user = userEvent.setup();
    const { onApplyBatch, sendTurn } = setup(replyNaming('Invoices'), contextClients(async () => { throw new Error('boom'); }));
    await sendText(user, 'add to invoices');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(within(card).getByTestId('ai-edit-reference-notes')).toHaveTextContent('couldn\'t find a work queue called "Invoices"');
    expect(sendTurn).toHaveBeenCalledTimes(1);
    expect(sendTurn.mock.calls[0][5]).toContain('Extractor');
    expect(sendTurn.mock.calls[0][5]).not.toContain('Work queues');

    const { properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBeUndefined();
  });

  it('when the queue list hangs, it is given up on after 5 seconds, the other lists still arrive and the turn is still sent', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    const { onApplyBatch, sendTurn } = setup(replyNaming(OWN_QUEUE_ID), contextClients(() => new Promise<WorkQueueSummary[]>(() => undefined)));
    await sendText(user, 'add to my queue');
    expect(sendTurn).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(5000);
    const card = await screen.findByTestId('ai-edit-preview');
    expect(sendTurn).toHaveBeenCalledTimes(1);
    expect(sendTurn.mock.calls[0][5]).toContain('Extractor');
    expect(sendTurn.mock.calls[0][5]).not.toContain('Work queues');
    expect(card).toBeInTheDocument();

    const { properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBeUndefined();
  });
});

describe('WorkflowStudioChatPanel resolves exactly', () => {
  const twoQueues = async (): Promise<WorkQueueSummary[]> => [queue('Invoices', PROJECT, OWN_QUEUE_ID), queue('Payroll', OTHER_PROJECT, FOREIGN_QUEUE_ID)];

  it('puts exactly the project\'s queue id on the applied node when the model names it', async () => {
    const user = userEvent.setup();
    const { onApplyBatch } = setup(replyNaming('invoices'), contextClients(twoQueues));
    await sendText(user, 'add to invoices');
    const { properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBe(OWN_QUEUE_ID);
  });

  it('refuses two queues of the same name as ambiguous and leaves the property empty', async () => {
    const user = userEvent.setup();
    const twins = async (): Promise<WorkQueueSummary[]> => [queue('Invoices', PROJECT, OWN_QUEUE_ID), queue('invoices', PROJECT, SECOND_QUEUE_ID)];
    const { onApplyBatch } = setup(replyNaming('Invoices'), contextClients(twins));
    await sendText(user, 'add to invoices');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(within(card).getByTestId('ai-edit-reference-notes')).toHaveTextContent('More than one work queue is called "Invoices"');
    const { raw, properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBeUndefined();
    expect(raw).not.toContain(OWN_QUEUE_ID);
    expect(raw).not.toContain(SECOND_QUEUE_ID);
  });

  it('refuses a raw foreign queue id and never shows or applies it', async () => {
    const user = userEvent.setup();
    const { onApplyBatch } = setup(replyNaming(FOREIGN_QUEUE_ID), contextClients(twoQueues));
    await sendText(user, 'add to that queue');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(card.textContent).not.toContain(FOREIGN_QUEUE_ID);
    const { raw, properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBeUndefined();
    expect(raw).not.toContain(FOREIGN_QUEUE_ID);
  });

  it('accepts the project\'s own queue id written by the model', async () => {
    const user = userEvent.setup();
    const { onApplyBatch } = setup(replyNaming(OWN_QUEUE_ID), contextClients(twoQueues));
    await sendText(user, 'add to it');
    const { properties } = await applyAndReadNode(user, onApplyBatch);
    expect(properties.QueueId).toBe(OWN_QUEUE_ID);
  });
});

describe('WorkflowStudioChatPanel sendTurn shape', () => {
  it('with a project but every list empty, uses exactly the old 5-argument form (no context)', async () => {
    const user = userEvent.setup();
    const empty: ProjectContextClients = { ...contextClients(async () => []), agents: { listAgents: async () => [] } };
    const { sendTurn } = setup('Just an answer.', empty);
    await sendText(user, 'hello');
    expect(await screen.findByText('Just an answer.')).toBeInTheDocument();
    expect(sendTurn.mock.calls[0]).toHaveLength(5);
    expect(sendTurn.mock.calls[0][4]).toBe(WF);
  });

  it('with a project, context and a non-GUID workflow id, passes null for the workflow id in the 6-argument form', async () => {
    const user = userEvent.setup();
    const { sendTurn } = setup('Just an answer.', contextClients(async () => []), { workflowId: 'not-saved-yet' });
    await sendText(user, 'hello');
    expect(await screen.findByText('Just an answer.')).toBeInTheDocument();
    expect(sendTurn.mock.calls[0]).toHaveLength(6);
    expect(sendTurn.mock.calls[0][4]).toBeNull();
    expect(sendTurn.mock.calls[0][5]).toContain('Extractor');
  });

  it('with no project and a non-GUID workflow id, uses the old 4-argument form', async () => {
    const user = userEvent.setup();
    const { sendTurn } = setup('Just an answer.', contextClients(async () => []), { projectId: null, workflowId: 'not-saved-yet' });
    await sendText(user, 'hello');
    expect(await screen.findByText('Just an answer.')).toBeInTheDocument();
    expect(sendTurn.mock.calls[0]).toHaveLength(4);
  });
});
