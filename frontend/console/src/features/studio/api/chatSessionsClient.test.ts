// File: chatSessionsClient.test.ts
// Proves the real HTTP clients (against MSW) build the right requests for the sessions endpoints
// and the chat endpoint's SessionId, and that resumeOrCreateSession resumes only a session the
// caller OWNS (never auto-opening a shared one) and creates when there is none.

import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from '@/shared/api/mocks/server';
import { HttpChatSessionsClient, isGuid, resumeOrCreateSession, type ChatSessionSummary, type IChatSessionsClient } from './chatSessionsClient';
import { HttpWorkflowStudioChatClient } from './workflowStudioChatClient';

const WF = '11111111-1111-1111-1111-111111111111';
const PROJ = '22222222-2222-2222-2222-222222222222';

const summary = (id: string, isOwner: boolean): ChatSessionSummary => ({
  sessionId: id,
  title: id,
  projectId: PROJ,
  workflowId: WF,
  updatedAt: '2026-11-01T00:00:00Z',
  isOwner,
  ownerUserId: 'owner',
});

describe('HttpChatSessionsClient', () => {
  const client = new HttpChatSessionsClient();

  it('lists with the workflowId (and projectId) filter', async () => {
    let url = '';
    mockServer.use(
      http.get('/api/v1/workflow-studio/sessions', ({ request }) => {
        url = request.url;
        return HttpResponse.json([summary('s1', true)]);
      }),
    );
    const result = await client.listSessions({ workflowId: WF, projectId: PROJ });
    expect(new URL(url).searchParams.get('workflowId')).toBe(WF);
    expect(new URL(url).searchParams.get('projectId')).toBe(PROJ);
    expect(result).toHaveLength(1);
  });

  it('creates a session scoped to project and workflow', async () => {
    let body: unknown;
    mockServer.use(
      http.post('/api/v1/workflow-studio/sessions', async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ sessionId: 'new' }, { status: 201 });
      }),
    );
    expect(await client.createSession({ projectId: PROJ, workflowId: WF }, 'T')).toEqual({ sessionId: 'new' });
    expect(body).toEqual({ projectId: PROJ, workflowId: WF, title: 'T' });
  });

  it('loads a session, defaulting a missing sharedWithUserIds to []', async () => {
    mockServer.use(
      http.get('/api/v1/workflow-studio/sessions/s1', () =>
        HttpResponse.json({ sessionId: 's1', title: 't', projectId: null, workflowId: WF, ownerUserId: 'o', isOwner: false, messages: [] }),
      ),
    );
    expect((await client.getSession('s1')).sharedWithUserIds).toEqual([]);
  });

  it('shares and revokes via the share routes', async () => {
    const seen: string[] = [];
    mockServer.use(
      http.post('/api/v1/workflow-studio/sessions/s1/share', async ({ request }) => {
        seen.push(`POST ${JSON.stringify(await request.json())}`);
        return new HttpResponse(null, { status: 204 });
      }),
      http.delete('/api/v1/workflow-studio/sessions/s1/share/u2', () => {
        seen.push('DELETE u2');
        return new HttpResponse(null, { status: 204 });
      }),
    );
    await client.shareSession('s1', 'u2');
    await client.revokeShare('s1', 'u2');
    expect(seen).toEqual(['POST {"userId":"u2"}', 'DELETE u2']);
  });
});

describe('HttpWorkflowStudioChatClient session wiring', () => {
  it('sends the SessionId on a turn, and null when there is none', async () => {
    const bodies: Array<Record<string, unknown>> = [];
    mockServer.use(
      http.post('/api/v1/workflow-studio/chat', async ({ request }) => {
        bodies.push((await request.json()) as Record<string, unknown>);
        return HttpResponse.json({ completionText: 'hi', isError: false, errorMessage: null });
      }),
    );
    const chat = new HttpWorkflowStudioChatClient();
    await chat.sendTurn('{}', [{ role: 'user', content: 'a' }], '', 's1');
    await chat.sendTurn('{}', [{ role: 'user', content: 'a' }], '');
    expect(bodies[0].sessionId).toBe('s1');
    expect(bodies[1].sessionId).toBeNull();
  });
});

describe('resumeOrCreateSession', () => {
  function fake(list: ChatSessionSummary[]): IChatSessionsClient & { created: number } {
    const f = {
      created: 0,
      listSessions: async () => list,
      createSession: async () => {
        f.created += 1;
        return { sessionId: 'created' };
      },
      getSession: async () => {
        throw new Error('unused');
      },
      shareSession: async () => undefined,
      revokeShare: async () => undefined,
    };
    return f;
  }

  it('resumes the most recent session the caller owns', async () => {
    const f = fake([summary('shared-newest', false), summary('mine-newest', true), summary('mine-old', true)]);
    const r = await resumeOrCreateSession(f, { projectId: PROJ, workflowId: WF });
    expect(r).toMatchObject({ sessionId: 'mine-newest', created: false });
    expect(f.created).toBe(0);
  });

  it('creates a session when the caller owns none, even if one is shared with them', async () => {
    const f = fake([summary('shared', false)]);
    const r = await resumeOrCreateSession(f, { projectId: PROJ, workflowId: WF }, 'Title');
    expect(r).toMatchObject({ sessionId: 'created', created: true });
    expect(f.created).toBe(1);
  });
});

describe('isGuid', () => {
  it('accepts GUIDs and rejects free text / empty', () => {
    expect(isGuid(WF)).toBe(true);
    expect(isGuid('my-workflow')).toBe(false);
    expect(isGuid('')).toBe(false);
    expect(isGuid(null)).toBe(false);
  });
});
