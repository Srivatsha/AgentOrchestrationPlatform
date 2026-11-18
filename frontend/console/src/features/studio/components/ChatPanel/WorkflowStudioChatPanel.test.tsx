// File: WorkflowStudioChatPanel.test.tsx
// End-to-end behaviour of the chat panel over injected fake clients: transcript restore on open,
// every turn carrying the SessionId, the preview card (nothing applies until the author says so,
// partial apply, invalid-subset blocking, one APPLY_BATCH), discard, the session switcher, and
// "Fix with AI" arriving through the prompt bus.

import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { ChatSessionDetail, ChatSessionSummary, IChatSessionsClient } from '../../api/chatSessionsClient';
import type { IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';
import { requestAiPrompt } from '../../domain/aiEditing/aiPromptBus';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { WorkflowStudioChatPanel } from './WorkflowStudioChatPanel';

const WF = '11111111-1111-1111-1111-111111111111';
const ME = 'aaaaaaaa-0000-0000-0000-000000000001';
const OTHER = 'bbbbbbbb-0000-0000-0000-000000000002';

const nodeTypes: NodeTypeRegistry = new Map<string, INodeTypeDefinition>([
  ['decision', { typeId: 'decision', category: 'decision', displayName: 'Decision', getPropertySchema: () => ({}), validate: () => [] }],
]);
const graph: WorkflowGraph = {
  startNodeId: 'start',
  nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} }],
  edges: [],
};

const OPS_REPLY =
  'Adding a check.\n```workflow-operations\n' +
  JSON.stringify([
    { op: 'add_node', nodeId: 'check', nodeType: 'decision', displayName: 'Check amount' },
    { op: 'add_edge', fromNodeId: 'start', toNodeId: 'check', conditionType: 'OnSuccess' },
  ]) +
  '\n```';

function summary(id: string, isOwner: boolean, title = id): ChatSessionSummary {
  return { sessionId: id, title, projectId: null, workflowId: WF, updatedAt: '2026-11-01T00:00:00Z', isOwner, ownerUserId: isOwner ? ME : OTHER };
}

function detail(id: string, isOwner: boolean, messages: ChatSessionDetail['messages'] = []): ChatSessionDetail {
  return { sessionId: id, title: id, projectId: null, workflowId: WF, ownerUserId: isOwner ? ME : OTHER, isOwner, messages, sharedWithUserIds: [] };
}

function setup(options: { reply?: string; stored?: ChatSessionDetail['messages']; sessions?: ChatSessionSummary[]; details?: Record<string, ChatSessionDetail> } = {}) {
  const sessions = options.sessions ?? [summary('s1', true, 'Mine')];
  const details = options.details ?? { s1: detail('s1', true, options.stored ?? []) };
  const sessionsClient: IChatSessionsClient = {
    listSessions: vi.fn(async () => sessions),
    createSession: vi.fn(async () => ({ sessionId: 'new' })),
    getSession: vi.fn(async (id: string) => details[id]),
    shareSession: vi.fn(async () => undefined),
    revokeShare: vi.fn(async () => undefined),
  };
  const client: IWorkflowStudioChatClient = {
    sendTurn: vi.fn(async () => ({ kind: 'replied' as const, content: options.reply ?? OPS_REPLY })),
  };
  const onApplyBatch = vi.fn();
  render(
    <WorkflowStudioChatPanel
      client={client}
      graphJson="{}"
      graph={graph}
      nodeTypes={nodeTypes}
      onApplyBatch={onApplyBatch}
      workflowId={WF}
      projectId={null}
      currentUserId={ME}
      sessionsClient={sessionsClient}
      projectClient={{ listMembers: async () => [] } as never}
    />,
  );
  return { client, sessionsClient, onApplyBatch };
}

async function sendText(text: string): Promise<void> {
  const box = await screen.findByLabelText('Message the AI assistant');
  await userEvent.type(box, text);
  await userEvent.click(screen.getByRole('button', { name: 'Send' }));
}

describe('WorkflowStudioChatPanel', () => {
  it('restores the persisted transcript on open, hiding the raw operations JSON', async () => {
    setup({
      stored: [
        { role: 'user', content: 'add a check', createdAt: '' },
        { role: 'assistant', content: OPS_REPLY, createdAt: '' },
      ],
    });
    expect(await screen.findByText('add a check')).toBeInTheDocument();
    expect(screen.getByText('Adding a check.')).toBeInTheDocument();
    expect(screen.queryByText(/workflow-operations/)).not.toBeInTheDocument();
  });

  it('sends the SessionId with every turn and shows a preview instead of applying', async () => {
    const { client, onApplyBatch } = setup();
    await sendText('add a check');
    const card = await screen.findByTestId('ai-edit-preview');
    expect(client.sendTurn).toHaveBeenCalledWith('{}', [{ role: 'user', content: 'add a check' }], expect.any(String), 's1', WF);
    expect(within(card).getByText('Add node "Check amount" (Decision)')).toBeInTheDocument();
    expect(within(card).getByText('Connect Start → Check amount (OnSuccess)')).toBeInTheDocument();
    expect(onApplyBatch).not.toHaveBeenCalled();
  });

  it('applies all changes as ONE batch', async () => {
    const { onApplyBatch } = setup();
    await sendText('add a check');
    await userEvent.click(await screen.findByRole('button', { name: 'Apply all' }));
    expect(onApplyBatch).toHaveBeenCalledTimes(1);
    expect(onApplyBatch.mock.calls[0][0]).toHaveLength(2);
    expect(await screen.findByText('Changes applied')).toBeInTheDocument();
  });

  it('blocks an invalid subset with the reason, and allows a valid one', async () => {
    const { onApplyBatch } = setup();
    await sendText('add a check');
    // Deselect the node but keep its edge: the edge now points at nothing.
    await userEvent.click(await screen.findByTestId('ai-edit-change-0'));
    expect(screen.getByRole('button', { name: 'Apply selected' })).toBeDisabled();
    expect(screen.getByTestId('ai-edit-selection-error')).toHaveTextContent('Operation 2');

    // Re-select the node, drop the edge: the node would be unreachable from start - also blocked.
    await userEvent.click(screen.getByTestId('ai-edit-change-0'));
    await userEvent.click(screen.getByTestId('ai-edit-change-1'));
    expect(screen.getByRole('button', { name: 'Apply selected' })).toBeDisabled();
    expect(screen.getByTestId('ai-edit-selection-error')).toHaveTextContent('no path from the start node');

    // Both checked again: valid.
    await userEvent.click(screen.getByTestId('ai-edit-change-1'));
    await userEvent.click(screen.getByRole('button', { name: 'Apply selected' }));
    expect(onApplyBatch).toHaveBeenCalledTimes(1);
  });

  it('discards without touching the graph', async () => {
    const { onApplyBatch } = setup();
    await sendText('add a check');
    await userEvent.click(await screen.findByRole('button', { name: 'Discard' }));
    expect(await screen.findByText('Changes discarded')).toBeInTheDocument();
    expect(onApplyBatch).not.toHaveBeenCalled();
  });

  it('switches to a shared-with-me session, labelled with its owner, and loads its transcript', async () => {
    setup({
      sessions: [summary('s1', true, 'Mine'), summary('s2', false, 'Teammate chat')],
      details: {
        s1: detail('s1', true),
        s2: detail('s2', false, [{ role: 'user', content: 'from teammate', createdAt: '' }]),
      },
    });
    const select = await screen.findByLabelText('Chat session');
    await waitFor(() => expect(within(select).getAllByRole('option')).toHaveLength(2));
    expect(screen.getByRole('option', { name: /Teammate chat \(shared by Member bbbbbbbb\)/ })).toBeInTheDocument();
    await userEvent.selectOptions(select, 's2');
    expect(await screen.findByText('from teammate')).toBeInTheDocument();
    // Sharing is owner-only: no Share button while viewing someone else's session.
    expect(screen.queryByRole('button', { name: 'Share this chat' })).not.toBeInTheDocument();
  });

  it('turns a "Fix with AI" prompt into a normal user turn', async () => {
    const { client } = setup();
    await screen.findByLabelText('Chat session');
    await act(async () => {
      requestAiPrompt('Please fix CYCLE_NO_EXIT');
    });
    await waitFor(() => expect(client.sendTurn).toHaveBeenCalled());
    expect((client.sendTurn as ReturnType<typeof vi.fn>).mock.calls[0][1]).toEqual([{ role: 'user', content: 'Please fix CYCLE_NO_EXIT' }]);
    expect(await screen.findByTestId('ai-edit-preview')).toBeInTheDocument();
  });
});
