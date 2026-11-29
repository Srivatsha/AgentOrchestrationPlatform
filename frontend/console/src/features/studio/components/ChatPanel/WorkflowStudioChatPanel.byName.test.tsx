// File: WorkflowStudioChatPanel.byName.test.tsx
// Panel-level behaviour of the Studio assistant working by name (17e), over injected fake clients: the project's names are sent as the
// turn's context (and never an id), the proposal card shows the resolved queue or a plain refusal for a name from another project,
// applying puts the queue's id on the node while a refused property is left empty, and a list that fails to load does not block sending.

import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { ChatSessionDetail, IChatSessionsClient } from '../../api/chatSessionsClient';
import type { IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import type { ProjectContextClients } from './projectContextLoader';
import { WorkflowStudioChatPanel } from './WorkflowStudioChatPanel';

const WF = '11111111-1111-1111-1111-111111111111';
const PROJECT = '55555555-5555-4555-8555-555555555555';
const OTHER_PROJECT = '66666666-6666-4666-8666-666666666666';
const OWN_QUEUE_ID = '77777777-7777-4777-8777-777777777777';
const OTHER_QUEUE_ID = '88888888-8888-4888-8888-888888888888';

const nodeTypes: NodeTypeRegistry = new Map<string, INodeTypeDefinition>([
  ['queue.add_item', { typeId: 'queue.add_item', category: 'action', displayName: 'Add to work queue', getPropertySchema: () => ({}), validate: () => [] }],
]);
const graph: WorkflowGraph = { startNodeId: 'start', nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} }], edges: [] };

/** A reply that adds an "Add to work queue" step naming `queue`, wired from start. */
function replyNaming(queue: string): string {
  return (
    'Adding it.\n```workflow-operations\n' +
    JSON.stringify([
      { op: 'add_node', nodeId: 'enqueue', nodeType: 'queue.add_item', displayName: 'Queue it', properties: { QueueId: queue } },
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'enqueue', conditionType: 'Always' },
    ]) +
    '\n```'
  );
}

/** Fake context clients: two queues (one per project) with an id-bearing agent, and optional failures. */
function contextClients(options: { failQueues?: boolean; failAssets?: boolean } = {}): ProjectContextClients {
  return {
    queues: {
      listQueues: vi.fn(async () => {
        if (options.failQueues) throw new Error('boom');
        return [
          { queueId: OWN_QUEUE_ID, name: 'Invoices', projectId: PROJECT },
          { queueId: OTHER_QUEUE_ID, name: 'Payroll', projectId: OTHER_PROJECT },
        ] as never;
      }),
    },
    agents: { listAgents: vi.fn(async () => [{ agentId: '99999999-9999-4999-8999-999999999999', projectId: PROJECT, name: 'Extractor', description: null, latestPublishedVersionNumber: 2 }] as never) },
    tools: { listTools: vi.fn(async () => []) },
    links: { listForProject: vi.fn(async () => [{ status: 'Approved', connection: { id: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', name: 'ERP database', typeKey: 'sql-server' } }, { status: 'WaitingForApproval', connection: { id: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd', name: 'Unapproved one', typeKey: 'rest-api' } }] as never) },
    assets: {
      listAssets: vi.fn(async () => {
        if (options.failAssets) throw new Error('boom');
        return [{ name: 'MaxAmount', projectId: PROJECT, assetTypeName: 'Integer', valuePreview: 'super-secret-value' }] as never;
      }),
    },
  };
}

function setup(reply: string, clients: ProjectContextClients) {
  const sessionsClient: IChatSessionsClient = {
    listSessions: vi.fn(async () => []),
    createSession: vi.fn(async () => ({ sessionId: 's1' })),
    getSession: vi.fn(async () => ({ sessionId: 's1', title: 's1', projectId: PROJECT, workflowId: WF, ownerUserId: 'u', isOwner: true, messages: [], sharedWithUserIds: [] }) as ChatSessionDetail),
    shareSession: vi.fn(async () => undefined),
    revokeShare: vi.fn(async () => undefined),
  };
  const client: IWorkflowStudioChatClient = { sendTurn: vi.fn(async () => ({ kind: 'replied' as const, content: reply })) };
  const onApplyBatch = vi.fn();
  render(
    <WorkflowStudioChatPanel
      client={client}
      graphJson="{}"
      graph={graph}
      nodeTypes={nodeTypes}
      onApplyBatch={onApplyBatch}
      workflowId={WF}
      projectId={PROJECT}
      currentUserId="u"
      sessionsClient={sessionsClient}
      projectClient={{ listMembers: async () => [] } as never}
      contextClients={clients}
    />,
  );
  return { client, onApplyBatch };
}

async function sendText(text: string): Promise<void> {
  await userEvent.type(await screen.findByLabelText('Message the AI assistant'), text);
  await userEvent.click(screen.getByRole('button', { name: 'Send' }));
}

describe('WorkflowStudioChatPanel by name', () => {
  it('sends the project context (names only), and applies the resolved queue id when the model names the project queue', async () => {
    const { client, onApplyBatch } = setup(replyNaming('invoices'), contextClients());
    await sendText('add to the invoices queue');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(within(card).getByTestId('ai-edit-reference-notes')).toHaveTextContent('Matched: Work queue: "Invoices"');

    const call = (client.sendTurn as ReturnType<typeof vi.fn>).mock.calls[0];
    const context = call[5] as string;
    expect(context).toContain('"Invoices"');
    expect(context).toContain('"Extractor (published v2)"');
    expect(context).toContain('"ERP database [sql-server]"');
    expect(context).toContain('"MaxAmount [Integer]"');
    expect(context).not.toContain('Payroll');
    expect(context).not.toContain('Unapproved one');
    expect(context).not.toContain('super-secret-value');
    expect(context).not.toMatch(/[0-9a-f]{8}-[0-9a-f]{4}-/i);

    await userEvent.click(within(card).getByRole('button', { name: 'Apply all' }));
    const actions = onApplyBatch.mock.calls[0][0] as { type: string; node?: { properties: Record<string, string> } }[];
    const added = actions.find((a) => a.type === 'ADD_NODE');
    expect(JSON.stringify(added)).toContain(OWN_QUEUE_ID);
  });

  it('refuses a queue that exists only in another project, shows why, and leaves the property empty on apply', async () => {
    const { onApplyBatch } = setup(replyNaming('Payroll'), contextClients());
    await sendText('add to payroll');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(within(card).getByTestId('ai-edit-reference-notes')).toHaveTextContent('couldn\'t find a work queue called "Payroll" in this project');
    expect(card.textContent).not.toContain(OTHER_QUEUE_ID);

    await userEvent.click(within(card).getByRole('button', { name: 'Apply all' }));
    const serialized = JSON.stringify(onApplyBatch.mock.calls[0][0]);
    expect(serialized).not.toContain(OTHER_QUEUE_ID);
    expect(serialized).not.toContain('Payroll');
  });

  it('still sends, without the failed category, when a list fails to load', async () => {
    const { client } = setup('Just an answer, no changes.', contextClients({ failQueues: true, failAssets: true }));
    await sendText('what can you do');
    expect(await screen.findByText('Just an answer, no changes.')).toBeInTheDocument();
    const context = (client.sendTurn as ReturnType<typeof vi.fn>).mock.calls[0][5] as string;
    expect(context).not.toContain('Work queues');
    expect(context).not.toContain('Assets');
    expect(context).toContain('Agents');
  });
});
