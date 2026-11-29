// File: workflowStudioChatClient.test.ts
// Added 2026-11-29 (review cycle 1 of build-capability-catalog-and-assistant, 17e). Proves the request body of the real HttpWorkflowStudioChatClient
// against a stubbed fetch (the real apiFetch runs): the optional projectContext is included only when it is non-empty, so a turn without
// context has exactly the body it had before the field existed.

import { afterEach, describe, expect, it, vi } from 'vitest';
import { HttpWorkflowStudioChatClient } from './workflowStudioChatClient';

afterEach(() => vi.unstubAllGlobals());

/** Sends one turn with the given trailing arguments and returns the parsed request body. */
async function bodyFor(...tail: (string | null | undefined)[]): Promise<Record<string, unknown>> {
  const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ completionText: 'ok', isError: false, errorMessage: null }), { status: 200 }));
  vi.stubGlobal('fetch', fetchMock);
  const [sessionId, workflowId, projectContext] = tail;
  await new HttpWorkflowStudioChatClient().sendTurn('{}', [{ role: 'user', content: 'hi' }], '- decision', sessionId, workflowId, projectContext);
  const [url, init] = fetchMock.mock.calls[0];
  expect(url).toBe('/api/v1/workflow-studio/chat');
  return JSON.parse(init.body) as Record<string, unknown>;
}

describe('HttpWorkflowStudioChatClient project context', () => {
  it('includes projectContext when there is some', async () => {
    const body = await bodyFor('s1', 'w1', 'Work queues (1): "Invoices"');
    expect(body.projectContext).toBe('Work queues (1): "Invoices"');
    expect(body.workflowId).toBe('w1');
  });

  it('leaves the field out when it is undefined, null or empty', async () => {
    for (const context of [undefined, null, '']) {
      const body = await bodyFor('s1', 'w1', context);
      expect('projectContext' in body).toBe(false);
    }
  });

  it('keeps the old body exactly when only the first four arguments are given', async () => {
    const body = await bodyFor('s1');
    expect(Object.keys(body).sort()).toEqual(['availableNodeTypesDescription', 'messages', 'sessionId', 'workflowGraphJson', 'workflowId']);
    expect(body.workflowId).toBeNull();
  });
});
