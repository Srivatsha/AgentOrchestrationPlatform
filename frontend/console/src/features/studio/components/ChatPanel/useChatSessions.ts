// File: useChatSessions.ts
// React state for the chat panel's persistent sessions: resume-or-create on opening a workflow,
// the switcher list (mine + shared with me), switching, "New chat", and the active session's
// sharing info. The decision logic lives in chatSessionsClient.ts (unit-tested); this hook only
// sequences it and guards against stale async results.
//
// Persistence is best-effort by design: if the workflow id is not a real GUID (e.g. still being
// typed), or the sessions API fails, status becomes 'unavailable' and the panel keeps working as
// an ephemeral chat - and says so - rather than blocking the author's AI assistance on storage.

import { useCallback, useEffect, useRef, useState } from 'react';
import {
  defaultSessionTitle,
  isGuid,
  resumeOrCreateSession,
  type ChatSessionDetail,
  type ChatSessionMessage,
  type ChatSessionSummary,
  type IChatSessionsClient,
} from '../../api/chatSessionsClient';

/** Lifecycle of the active session. */
export type ChatSessionsStatus = 'loading' | 'ready' | 'unavailable';

interface UseChatSessionsArgs {
  readonly client: IChatSessionsClient;
  readonly workflowId: string;
  readonly projectId: string | null;
  /** Called with the persisted transcript whenever a session is opened (empty array for none/new). */
  readonly onTranscriptLoaded: (messages: readonly ChatSessionMessage[]) => void;
}

/** What the hook exposes to the panel. */
export interface ChatSessionsState {
  readonly status: ChatSessionsStatus;
  readonly error: string | null;
  readonly sessions: readonly ChatSessionSummary[];
  readonly activeSessionId: string | null;
  readonly detail: ChatSessionDetail | null;
  selectSession(sessionId: string): Promise<void>;
  newChat(): Promise<void>;
  /** Re-reads the list (after a turn bumps UpdatedAt) without touching the open transcript. */
  refreshList(): Promise<void>;
  /** Re-reads the open session's detail (after a share/revoke changed its sharing info). */
  refreshDetail(): Promise<void>;
}

/** Manages the persistent-session lifecycle for one workflow. */
export function useChatSessions({ client, workflowId, projectId, onTranscriptLoaded }: UseChatSessionsArgs): ChatSessionsState {
  const [status, setStatus] = useState<ChatSessionsStatus>('loading');
  const [error, setError] = useState<string | null>(null);
  const [sessions, setSessions] = useState<readonly ChatSessionSummary[]>([]);
  const [activeSessionId, setActiveSessionId] = useState<string | null>(null);
  const [detail, setDetail] = useState<ChatSessionDetail | null>(null);

  // Bumped on every workflow change / switch so a slow response for an old target is discarded.
  const generation = useRef(0);
  // De-duplicates resume-or-create for one workflow: React StrictMode runs effects twice in dev,
  // which would otherwise create two empty sessions for a workflow with none.
  const inFlight = useRef(new Map<string, Promise<Awaited<ReturnType<typeof resumeOrCreateSession>>>>());
  const onLoadedRef = useRef(onTranscriptLoaded);
  onLoadedRef.current = onTranscriptLoaded;

  const scopeProjectId = isGuid(projectId) ? projectId : null;

  const openSession = useCallback(
    async (sessionId: string, gen: number): Promise<boolean> => {
      const loaded = await client.getSession(sessionId);
      if (gen !== generation.current) return false;
      setActiveSessionId(sessionId);
      setDetail(loaded);
      onLoadedRef.current(loaded.messages);
      return true;
    },
    [client],
  );

  const refreshList = useCallback(async (): Promise<void> => {
    if (!isGuid(workflowId)) return;
    const gen = generation.current;
    const list = await client.listSessions({ projectId: scopeProjectId, workflowId });
    if (gen === generation.current) setSessions(list);
  }, [client, workflowId, scopeProjectId]);

  useEffect(() => {
    const gen = ++generation.current;
    setSessions([]);
    setActiveSessionId(null);
    setDetail(null);
    setError(null);
    onLoadedRef.current([]);

    if (!isGuid(workflowId)) {
      setStatus('unavailable');
      return;
    }
    setStatus('loading');

    let pending = inFlight.current.get(workflowId);
    if (!pending) {
      pending = resumeOrCreateSession(client, { projectId: scopeProjectId, workflowId });
      inFlight.current.set(workflowId, pending);
      void pending.then(
        () => inFlight.current.delete(workflowId),
        () => inFlight.current.delete(workflowId),
      );
    }

    pending
      .then(async (resolved) => {
        if (gen !== generation.current) return;
        const opened = await openSession(resolved.sessionId, gen);
        if (!opened) return;
        setStatus('ready');
        // A freshly created session is not in the list the resume step read.
        const list = resolved.created ? await client.listSessions({ projectId: scopeProjectId, workflowId }) : resolved.sessions;
        if (gen === generation.current) setSessions(list);
      })
      .catch((err: unknown) => {
        if (gen !== generation.current) return;
        setStatus('unavailable');
        setError(err instanceof Error ? err.message : 'Chat history is unavailable.');
      });
  }, [client, workflowId, scopeProjectId, openSession]);

  const selectSession = useCallback(
    async (sessionId: string): Promise<void> => {
      const gen = ++generation.current;
      try {
        await openSession(sessionId, gen);
      } catch (err) {
        if (gen === generation.current) setError(err instanceof Error ? err.message : 'Could not open that chat.');
      }
    },
    [openSession],
  );

  const newChat = useCallback(async (): Promise<void> => {
    if (!isGuid(workflowId)) return;
    const gen = ++generation.current;
    try {
      const { sessionId } = await client.createSession({ projectId: scopeProjectId, workflowId }, defaultSessionTitle());
      await openSession(sessionId, gen);
      const list = await client.listSessions({ projectId: scopeProjectId, workflowId });
      if (gen === generation.current) setSessions(list);
    } catch (err) {
      if (gen === generation.current) setError(err instanceof Error ? err.message : 'Could not start a new chat.');
    }
  }, [client, workflowId, scopeProjectId, openSession]);

  const refreshDetail = useCallback(async (): Promise<void> => {
    if (!activeSessionId) return;
    const gen = generation.current;
    const reloaded = await client.getSession(activeSessionId);
    if (gen === generation.current) setDetail(reloaded);
  }, [client, activeSessionId]);

  return { status, error, sessions, activeSessionId, detail, selectSession, newChat, refreshList, refreshDetail };
}
