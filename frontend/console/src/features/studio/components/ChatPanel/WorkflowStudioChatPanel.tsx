// File: WorkflowStudioChatPanel.tsx
// The right pane of Workflow Studio's VS-Code-style layout - a chat window for AI-assisted
// workflow editing, per the user's own spec ("right pane - AI assisted chat window to edit the
// workflows"). Calls the real POST /api/v1/workflow-studio/chat endpoint via
// HttpWorkflowStudioChatClient.
//
// Updated 2026-11-01 (AI-assistant wave):
// 1. PERSISTENT SESSIONS. Opening a workflow resumes the signed-in user's most recent session for
//    it (or creates one); every turn sends the SessionId so the server persists it and a reload
//    restores the transcript. A switcher lists mine + shared-with-me, "New chat" starts another,
//    and the owner can share/revoke via ShareSessionDialog. If persistence is impossible (the
//    workflow id is not a real GUID yet, or the sessions API is down) the panel degrades to an
//    ephemeral chat and says so - AI help is never blocked on storage.
// 2. PREVIEW BEFORE APPLYING. A reply's fenced ```workflow-operations block is still extracted and
//    validated against the LIVE graph/registry (aiWorkflowEditParser.ts), but it is no longer
//    applied on arrival: it becomes an AiEditPreviewCard whose per-change checkboxes let the
//    author Apply selected / Apply all / Discard. A chosen subset is re-validated with the same
//    rules (including reachability) against the graph as it is NOW, and applies as one
//    APPLY_BATCH - one undo step. An invalid block still shows an error and changes nothing.
// 3. FIX WITH AI. The ValidationPanel publishes a prefilled prompt on aiPromptBus; this panel
//    sends it as a normal user turn, so the reply flows through the same preview card.
// The raw JSON block is always stripped from what the user reads, including on transcript restore.
// Updated 2026-11-08 (build-console-design-system): the user bubble text uses the accent-ink token, and the props interface is exported for the author-only gate.

// Updated 2026-11-29 (17e, assistant works by name): each turn also sends a bounded, sanitized project context (names of the open project's queues, agents, tools, approved connections and assets, never ids or values), and a proposal's by-name references are resolved to this project's own ids (or refused with a plain note) before the preview is built. A list that fails to load is left out; sending is never blocked.

// Updated 2026-11-12 (build-llm-provider-settings): each turn sends the workflow's id (when it is a GUID) so usage and the provider key come from its project; a ProviderKeyMissing failure shows a friendly message linking to the project's AI keys tab.

import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { IconSparkles } from '@/shared/ui/icons';
import { HttpProjectClient } from '@/shared/api/HttpProjectClient';
import { HttpAgentCatalogClient } from '@/shared/api/HttpAgentCatalogClient';
import { HttpAssetClient } from '@/shared/api/HttpAssetClient';
import { HttpProjectLinksClient } from '@/shared/api/HttpProjectLinksClient';
import { HttpQueueClient } from '@/shared/api/HttpQueueClient';
import { HttpToolCatalogClient } from '@/shared/api/HttpToolCatalogClient';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import { HttpChatSessionsClient, isGuid, type ChatSessionMessage, type IChatSessionsClient } from '../../api/chatSessionsClient';
import type { ChatMessage, IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';
import { subscribeAiPrompts } from '../../domain/aiEditing/aiPromptBus';
import { describeAiOperations, validateSelection } from '../../domain/aiEditing/aiEditPreview';
import { EMPTY_PROJECT_CONTEXT_DATA, buildProjectContext, resolveNamedReferences, type ReferenceNote } from '../../domain/aiEditing/projectContext';
import { loadProjectContextData, type ProjectContextClients } from './projectContextLoader';
import { describeNodeTypesForPrompt, extractAiOperations, validateAiOperations, type AiGraphOperation } from '../../domain/aiEditing/aiWorkflowEditParser';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import type { GraphAction } from '../../state/graphHistoryReducer';
import { AiEditPreviewCard, type ProposalStatus } from './AiEditPreviewCard';
import { ChatSessionBar } from './ChatSessionBar';
import { ShareSessionDialog } from './ShareSessionDialog';
import { useChatSessions } from './useChatSessions';

const defaultSessionsClient = new HttpChatSessionsClient();
const defaultProjectClient = new HttpProjectClient();
const defaultContextClients: ProjectContextClients = {
  queues: new HttpQueueClient(),
  agents: new HttpAgentCatalogClient(),
  tools: new HttpToolCatalogClient(),
  links: new HttpProjectLinksClient(),
  assets: new HttpAssetClient(),
};

export interface WorkflowStudioChatPanelProps {
  /** The chat client - injected so tests can supply a fake. */
  client: IWorkflowStudioChatClient;
  /** The current graph, serialized once per send (not per keystroke) to ground the assistant's reply. */
  graphJson: string;
  /** The live graph document, read fresh at apply time (not just serialized) so operation validation always checks against the true current state. */
  graph: WorkflowGraph;
  /** The live node type registry, for both describing valid types to the model and validating its proposed operations. */
  nodeTypes: NodeTypeRegistry;
  /** Applies a validated batch of operations as one atomic, undoable graph change. */
  onApplyBatch: (actions: readonly GraphAction[]) => void;
  /** The open workflow's id. Sessions are scoped to it; a non-GUID (or empty) id means chat is not persisted. */
  workflowId: string;
  /** The selected project, scoping sessions and supplying share candidates (its members). */
  projectId: string | null;
  /** The signed-in user's id, to label ownership and exclude self from share candidates. */
  currentUserId: string | null;
  /** Sessions client - injected so tests can supply a fake. Defaults to the real HTTP client. */
  sessionsClient?: IChatSessionsClient;
  /** Project client for share candidates. Defaults to the real HTTP client. */
  projectClient?: IProjectClient;
  /** Read clients for the project context (queues, agents, tools, connection links, assets). Defaults to the real HTTP clients. */
  contextClients?: ProjectContextClients;
}

/** A pending/decided set of AI-proposed changes attached to a transcript entry. */
interface ProposalState {
  readonly operations: readonly AiGraphOperation[];
  readonly descriptions: readonly string[];
  readonly selected: readonly number[];
  readonly status: ProposalStatus;
  readonly appliedSummary?: string;
  /** What the by-name resolver did: references it resolved and ones it refused (with the reason). */
  readonly notes: readonly ReferenceNote[];
}

/** One rendered turn. `kind` distinguishes plain replies/user turns from an error or a change-proposal card, each styled differently. */
interface DisplayMessage extends ChatMessage {
  readonly kind?: 'error' | 'proposal';
  /** True for the "no provider key" failure, which renders a friendly message with a link to the project's AI keys tab. */
  readonly keyMissing?: boolean;
  readonly proposal?: ProposalState;
}

/** Removes the fenced ```workflow-operations block (if any) from the displayed text - the user sees the model's prose explanation, never the raw JSON it used to propose a change. */
export function stripOperationsBlock(replyText: string): string {
  return replyText.replace(/```workflow-operations\s*[\s\S]*?```/i, '').trim();
}

/** Maps a persisted transcript to display entries, hiding the raw operations JSON and dropping assistant turns that were only a block. */
export function toDisplayMessages(persisted: readonly ChatSessionMessage[]): DisplayMessage[] {
  const out: DisplayMessage[] = [];
  for (const m of persisted) {
    const content = m.role === 'assistant' ? stripOperationsBlock(m.content) : m.content;
    if (content) out.push({ role: m.role, content });
  }
  return out;
}

/** Renders the AI-assisted chat panel: session bar, a scrollable transcript plus a composer. */
export function WorkflowStudioChatPanel({
  client,
  graphJson,
  graph,
  nodeTypes,
  onApplyBatch,
  workflowId,
  projectId,
  currentUserId,
  sessionsClient = defaultSessionsClient,
  projectClient = defaultProjectClient,
  contextClients = defaultContextClients,
}: WorkflowStudioChatPanelProps) {
  const [messages, setMessages] = useState<DisplayMessage[]>([]);
  const [draft, setDraft] = useState('');
  const [isSending, setIsSending] = useState(false);
  const [isShareOpen, setIsShareOpen] = useState(false);
  const [queuedPrompt, setQueuedPrompt] = useState<string | null>(null);
  const isSendingRef = useRef(false);
  const graphJsonRef = useRef(graphJson);
  graphJsonRef.current = graphJson;
  const graphRef = useRef(graph);
  graphRef.current = graph;
  const nodeTypesRef = useRef(nodeTypes);
  nodeTypesRef.current = nodeTypes;

  const chatSessions = useChatSessions({
    client: sessionsClient,
    workflowId,
    projectId,
    onTranscriptLoaded: (persisted) => setMessages(toDisplayMessages(persisted)),
  });
  const activeSessionRef = useRef<string | null>(null);
  activeSessionRef.current = chatSessions.activeSessionId;

  // "Fix with AI" (and any future surface) hands prompts over via the bus; they are queued here
  // until the session has finished loading and no turn is in flight.
  useEffect(() => subscribeAiPrompts(setQueuedPrompt), []);
  useEffect(() => {
    if (queuedPrompt === null || chatSessions.status === 'loading' || isSendingRef.current) return;
    const prompt = queuedPrompt;
    setQueuedPrompt(null);
    void sendMessage(prompt);
    // sendMessage reads only refs and the latest `messages`/session via closure; re-running when they change is intended.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [queuedPrompt, chatSessions.status, isSending]);

  /** Sends `content` as a new user turn, then appends the assistant's real reply (or a surfaced error) once it resolves; a valid proposed graph edit becomes a preview card, never an immediate change. */
  async function sendMessage(rawContent: string): Promise<void> {
    const content = rawContent.trim();
    if (!content || isSendingRef.current) return;

    const sessionAtSend = chatSessions.activeSessionId;
    const userMessage: DisplayMessage = { role: 'user', content };
    const history: ChatMessage[] = [...messages, userMessage].filter((m) => !m.kind).map((m) => ({ role: m.role, content: m.content }));
    setMessages((prev) => [...prev, userMessage]);
    isSendingRef.current = true;
    setIsSending(true);

    /** Appends to the transcript only if the author is still on the session this turn started in. */
    const appendIfStillActive = (build: (prev: DisplayMessage[]) => DisplayMessage[]): void => {
      if (activeSessionRef.current === sessionAtSend) setMessages(build);
    };

    try {
      const availableNodeTypesDescription = describeNodeTypesForPrompt(nodeTypesRef.current);
      // The project's named things, loaded fresh for this turn. Never blocks: a failed list is just omitted.
      const contextData = projectId ? await loadProjectContextData(contextClients, projectId).catch(() => null) : null;
      const projectContext = contextData ? buildProjectContext(contextData) : '';
      // The workflow id is sent only when it is a real GUID (a new, unsaved workflow has none), so usage is attributed to its project.
      const result = projectContext
        ? await client.sendTurn(graphJsonRef.current, history, availableNodeTypesDescription, sessionAtSend, isGuid(workflowId) ? workflowId : null, projectContext)
        : isGuid(workflowId)
          ? await client.sendTurn(graphJsonRef.current, history, availableNodeTypesDescription, sessionAtSend, workflowId)
          : await client.sendTurn(graphJsonRef.current, history, availableNodeTypesDescription, sessionAtSend);
      if (result.kind !== 'replied') {
        const keyMissing = result.code === 'ProviderKeyMissing';
        appendIfStillActive((prev) => [
          ...prev,
          {
            role: 'assistant',
            content: keyMissing ? 'No AI key is set for the project of this workflow, so the assistant cannot reply.' : result.message,
            kind: 'error',
            keyMissing,
          },
        ]);
        return;
      }

      const proseOnly = stripOperationsBlock(result.content);
      const extraction = extractAiOperations(result.content);
      const entries: DisplayMessage[] = [];
      if (proseOnly) entries.push({ role: 'assistant', content: proseOnly });

      if (extraction.kind === 'invalid') {
        entries.push({ role: 'assistant', content: `I proposed a graph change but it didn't check out, so nothing was applied: ${extraction.errors.join(' ')}`, kind: 'error' });
      } else if (extraction.kind === 'operations' && extraction.operations.length > 0) {
        // Resolve by-name references against this project's own lists BEFORE validating or previewing; refused ones are dropped and noted.
        // Fail closed: with no project, or lists that could not be built, the resolver still runs against an empty context, so any by-name or by-id property is refused.
        const resolved = resolveNamedReferences(extraction.operations, contextData ?? EMPTY_PROJECT_CONTEXT_DATA, graphRef.current);
        const operations = resolved.operations;
        const validated = validateAiOperations(operations, graphRef.current, nodeTypesRef.current);
        if (validated.kind === 'invalid') {
          entries.push({ role: 'assistant', content: `I proposed a graph change but it didn't check out, so nothing was applied: ${validated.errors.join(' ')}`, kind: 'error' });
        } else {
          entries.push({
            role: 'assistant',
            content: 'Proposed changes',
            kind: 'proposal',
            proposal: {
              operations,
              descriptions: describeAiOperations(operations, graphRef.current, nodeTypesRef.current),
              selected: operations.map((_, i) => i),
              status: 'pending',
              notes: resolved.notes,
            },
          });
        }
      }
      appendIfStillActive((prev) => [...prev, ...entries]);
      void chatSessions.refreshList().catch(() => undefined);
    } catch (err) {
      appendIfStillActive((prev) => [
        ...prev,
        { role: 'assistant', content: err instanceof Error ? err.message : 'Something went wrong.', kind: 'error' },
      ]);
    } finally {
      isSendingRef.current = false;
      setIsSending(false);
    }
  }

  /** Sends what the author typed as a new turn. */
  function handleSend(): void {
    const content = draft;
    if (!content.trim() || isSending) return;
    setDraft('');
    void sendMessage(content);
  }

  /** Updates one proposal's state in place. */
  function patchProposal(messageIndex: number, patch: Partial<ProposalState>): void {
    setMessages((prev) =>
      prev.map((m, i) => (i === messageIndex && m.proposal ? { ...m, proposal: { ...m.proposal, ...patch } } : m)),
    );
  }

  /** Ticks or unticks one proposed change in an AI preview, so the author can apply only some of them. */
  function toggleChange(messageIndex: number, changeIndex: number): void {
    const proposal = messages[messageIndex]?.proposal;
    if (!proposal || proposal.status !== 'pending') return;
    const next = new Set(proposal.selected);
    if (next.has(changeIndex)) next.delete(changeIndex);
    else next.add(changeIndex);
    patchProposal(messageIndex, { selected: Array.from(next).sort((a, b) => a - b) });
  }

  /** Re-validates against the graph as it is NOW (it may have changed since the reply) and applies as one APPLY_BATCH. */
  function applyProposal(messageIndex: number, mode: 'selected' | 'all'): void {
    const proposal = messages[messageIndex]?.proposal;
    if (!proposal || proposal.status !== 'pending') return;
    const chosen = mode === 'all' ? proposal.operations.map((_, i) => i) : [...proposal.selected];
    const result = validateSelection(proposal.operations, new Set(chosen), graphRef.current, nodeTypesRef.current);
    if (result.kind !== 'ok') return;
    onApplyBatch(result.actions);
    patchProposal(messageIndex, { status: 'applied', selected: chosen, appliedSummary: result.summary });
  }

  const showPersistenceNotice = chatSessions.status === 'unavailable';

  return (
    // min-h-0 on the transcript below is load-bearing, not decorative: without it, a flex-grow
    // child defaults to min-height:auto (never shrinks below its own content's size), so a single
    // long AI reply grew this whole panel - and with it the page - instead of scrolling inside its
    // own bounded area. See AppShell.tsx's own header for the matching root-level fix; this is the
    // same bug, one level deeper. flex-shrink-0 on the header/composer keeps them pinned.
    <div className="flex flex-col h-full min-h-0">
      <div className="flex flex-shrink-0 items-center gap-2 px-3 py-2.5 border-b border-line">
        <IconSparkles size={16} className="text-accent" />
        <h2 className="text-sm font-display font-semibold text-ink">AI Assistant</h2>
      </div>

      {chatSessions.status !== 'unavailable' && (
        <ChatSessionBar
          sessions={chatSessions.sessions}
          activeSessionId={chatSessions.activeSessionId}
          currentUserId={currentUserId}
          canShare={chatSessions.detail?.isOwner === true}
          disabled={chatSessions.status === 'loading' || isSending}
          onSelect={(id) => void chatSessions.selectSession(id)}
          onNewChat={() => void chatSessions.newChat()}
          onShare={() => setIsShareOpen(true)}
        />
      )}

      <div className="flex-1 min-h-0 overflow-y-auto px-3 py-3 flex flex-col gap-2.5" aria-live="polite">
        {showPersistenceNotice && (
          <p className="text-[11px] text-ink-muted" data-testid="chat-not-persisted">
            {isGuid(workflowId)
              ? `Chat history isn't being saved right now${chatSessions.error ? ` (${chatSessions.error})` : ''}.`
              : 'Open a saved workflow to keep this conversation across reloads.'}
          </p>
        )}
        {chatSessions.error && !showPersistenceNotice && (
          <p role="alert" className="text-xs text-danger">
            {chatSessions.error}
          </p>
        )}
        {chatSessions.status === 'loading' && <p className="text-xs text-ink-soft">Loading conversation…</p>}
        {chatSessions.status !== 'loading' && messages.length === 0 && (
          <p className="text-xs text-ink-soft">
            Ask me to explain this workflow, suggest a node to add, or make a change - I can propose adding, editing, and removing nodes for you to review.
          </p>
        )}
        {messages.map((message, index) => {
          if (message.kind === 'proposal' && message.proposal) {
            const proposal = message.proposal;
            const selectedSet = new Set(proposal.selected);
            const allIndexes = new Set(proposal.operations.map((_, i) => i));
            return (
              <AiEditPreviewCard
                key={index}
                descriptions={proposal.descriptions}
                selected={selectedSet}
                status={proposal.status}
                appliedSummary={proposal.appliedSummary}
                notes={proposal.notes}
                selectionResult={validateSelection(proposal.operations, selectedSet, graph, nodeTypes)}
                allResult={validateSelection(proposal.operations, allIndexes, graph, nodeTypes)}
                onToggle={(changeIndex) => toggleChange(index, changeIndex)}
                onApplySelected={() => applyProposal(index, 'selected')}
                onApplyAll={() => applyProposal(index, 'all')}
                onDiscard={() => patchProposal(index, { status: 'discarded' })}
              />
            );
          }
          return (
            <div
              key={index}
              className={
                message.role === 'user'
                  ? 'self-end max-w-[90%] rounded-md bg-accent text-accent-ink px-3 py-2 text-sm whitespace-pre-wrap'
                  : message.kind === 'error'
                    ? 'self-start max-w-[90%] rounded-md border border-danger bg-danger-tint text-danger px-3 py-2 text-sm'
                    : 'self-start max-w-[90%] rounded-md bg-surface-2 text-ink px-3 py-2 text-sm whitespace-pre-wrap'
              }
            >
              {message.content}
              {message.keyMissing && (
                <>
                  {' '}
                  {projectId ? (
                    <Link to={`/projects/${projectId}?tab=ai-keys`} className="font-medium underline">
                      Set a key on the project's AI keys tab
                    </Link>
                  ) : (
                    <span>Ask an Admin or project owner to set a key on the project's AI keys tab.</span>
                  )}
                </>
              )}
            </div>
          );
        })}
        {isSending && <p className="text-xs text-ink-soft self-start">Thinking…</p>}
      </div>

      <form
        className="flex flex-shrink-0 items-end gap-2 p-2.5 border-t border-line"
        onSubmit={(e) => {
          e.preventDefault();
          handleSend();
        }}
      >
        <textarea
          value={draft}
          onChange={(e) => setDraft(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.shiftKey) {
              e.preventDefault();
              handleSend();
            }
          }}
          aria-label="Message the AI assistant"
          placeholder="Ask about this workflow…"
          rows={2}
          className="field-input flex-1 resize-none text-sm"
        />
        <button type="submit" disabled={isSending || !draft.trim()} className="btn-primary px-3 py-2 text-sm disabled:opacity-50">
          Send
        </button>
      </form>

      {isShareOpen && chatSessions.activeSessionId && chatSessions.detail?.isOwner && (
        <ShareSessionDialog
          sessionsClient={sessionsClient}
          projectClient={projectClient}
          sessionId={chatSessions.activeSessionId}
          projectId={projectId}
          currentUserId={currentUserId}
          sharedWithUserIds={chatSessions.detail.sharedWithUserIds}
          onChanged={() => void chatSessions.refreshDetail().catch(() => undefined)}
          onClose={() => setIsShareOpen(false)}
        />
      )}
    </div>
  );
}
