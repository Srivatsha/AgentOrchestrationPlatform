// File: WorkflowStudioChatPanel.llm.test.tsx
// Added 2026-11-12 (build-llm-provider-settings). Studio chat attributes its LLM usage to the workflow's project:
// the panel sends the open workflow's id with each turn (only when it is a real GUID), the real HTTP client puts
// `workflowId` in the request body, and a ProviderKeyMissing failure shows a friendly message that links to the
// project's AI keys tab instead of the raw server text.

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from '../../../api/mocks/server';
import type { IChatSessionsClient } from '../../api/chatSessionsClient';
import { HttpWorkflowStudioChatClient, type ChatTurnResult, type IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { WorkflowStudioChatPanel } from './WorkflowStudioChatPanel';

const WF = '11111111-1111-1111-1111-111111111111';
const PROJECT = '22222222-2222-2222-2222-222222222222';
const graph: WorkflowGraph = { startNodeId: 'start', nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} }], edges: [] };

/** Renders the panel over a chat client that answers with `result`. */
function setup(result: ChatTurnResult, workflowId = WF, projectId: string | null = PROJECT) {
  const sessionsClient: IChatSessionsClient = {
    listSessions: vi.fn(async () => []),
    createSession: vi.fn(async () => ({ sessionId: 's1' })),
    getSession: vi.fn(async () => {
      throw new Error('none');
    }),
    shareSession: vi.fn(async () => undefined),
    revokeShare: vi.fn(async () => undefined),
  };
  const client: IWorkflowStudioChatClient = { sendTurn: vi.fn(async () => result) };
  render(
    <MemoryRouter>
      <WorkflowStudioChatPanel
        client={client}
        graphJson="{}"
        graph={graph}
        nodeTypes={new Map() as NodeTypeRegistry}
        onApplyBatch={vi.fn()}
        workflowId={workflowId}
        projectId={projectId}
        currentUserId="aaaaaaaa-0000-0000-0000-000000000001"
        sessionsClient={sessionsClient}
        projectClient={{ listMembers: async () => [] } as never}
      />
    </MemoryRouter>,
  );
  return client;
}

/** Types and sends one message. */
async function send(text: string) {
  await userEvent.type(await screen.findByLabelText('Message the AI assistant'), text);
  await userEvent.click(screen.getByRole('button', { name: 'Send' }));
}

describe('Studio chat and project keys', () => {
  it('sends the open workflow id with the turn', async () => {
    const client = setup({ kind: 'replied', content: 'ok' });
    await send('hello');
    await screen.findByText('ok');
    const args = (client.sendTurn as ReturnType<typeof vi.fn>).mock.calls[0];
    expect(args[4]).toBe(WF);
  });

  it('shows a friendly message linking to the project AI keys tab on ProviderKeyMissing', async () => {
    setup({ kind: 'error', message: 'ProviderKeyMissing: no key for anthropic', code: 'ProviderKeyMissing' });
    await send('hello');
    expect(await screen.findByText(/No AI key is set for the project of this workflow/)).toBeInTheDocument();
    expect(screen.queryByText(/ProviderKeyMissing/)).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /AI keys tab/ })).toHaveAttribute('href', `/projects/${PROJECT}?tab=ai-keys`);
  });

  it('tells the user whom to ask when no project is known', async () => {
    setup({ kind: 'error', message: 'ProviderKeyMissing: x', code: 'ProviderKeyMissing' }, WF, null);
    await send('hello');
    expect(await screen.findByText(/Ask an Admin or project owner/)).toBeInTheDocument();
  });
});

describe('HttpWorkflowStudioChatClient workflow attribution', () => {
  it('puts workflowId in the body and maps a ProviderKeyMissing error message', async () => {
    const bodies: Array<Record<string, unknown>> = [];
    mockServer.use(
      http.post('/api/v1/workflow-studio/chat', async ({ request }) => {
        bodies.push((await request.json()) as Record<string, unknown>);
        return HttpResponse.json({ completionText: null, isError: true, errorMessage: 'ProviderKeyMissing: no key for anthropic' });
      }),
    );
    const result = await new HttpWorkflowStudioChatClient().sendTurn('{}', [{ role: 'user', content: 'a' }], '', 's1', WF);
    expect(bodies[0].workflowId).toBe(WF);
    expect(result).toMatchObject({ kind: 'error', code: 'ProviderKeyMissing' });
  });

  it('sends a null workflowId when none is given and keeps other errors uncoded', async () => {
    const bodies: Array<Record<string, unknown>> = [];
    mockServer.use(
      http.post('/api/v1/workflow-studio/chat', async ({ request }) => {
        bodies.push((await request.json()) as Record<string, unknown>);
        return HttpResponse.json({ completionText: null, isError: true, errorMessage: 'Provider timed out' });
      }),
    );
    const result = await new HttpWorkflowStudioChatClient().sendTurn('{}', [], '');
    expect(bodies[0].workflowId).toBeNull();
    expect(result).toEqual({ kind: 'error', message: 'Provider timed out' });
  });
});
