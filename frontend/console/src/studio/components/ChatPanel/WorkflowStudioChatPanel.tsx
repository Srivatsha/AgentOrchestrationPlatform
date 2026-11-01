// File: WorkflowStudioChatPanel.tsx
// The right pane of Workflow Studio's VS-Code-style layout - a chat window for AI-assisted
// workflow editing, per the user's own spec ("right pane - AI assisted chat window to edit the
// workflows"). Calls the real POST /api/v1/workflow-studio/chat endpoint via
// HttpWorkflowStudioChatClient.
//
// Updated 2026-11-01, per the user's own follow-up request: "based on the chat box, ai should be
// able to build/edit/update the workflow nodes." A reply's fenced ```workflow-operations block
// (see aiWorkflowEditParser.ts and WorkflowStudioChatController.cs's own SystemPromptPrefix) is
// extracted, validated against the LIVE graph/node-type registry, and - only if every operation in
// the batch is valid - applied via the parent's onApplyBatch callback as one atomic, undoable
// change. The raw JSON block is stripped from what the user sees; a short, distinct confirmation
// bubble replaces it ("Applied: 2 nodes, 1 edge"), separate from the model's own prose explanation,
// so the transcript stays readable - an invalid batch shows a clear error instead and changes
// nothing, the same "never partially apply, never silently fail" discipline this app applies
// everywhere else.

import { useRef, useState } from 'react';
import { IconCheck, IconSparkles } from '../../../components/icons';
import type { ChatMessage, IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';
import { describeNodeTypesForPrompt, parseAiWorkflowEditBlock } from '../../domain/aiEditing/aiWorkflowEditParser';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import type { GraphAction } from '../../state/graphHistoryReducer';

interface WorkflowStudioChatPanelProps {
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
}

/** One rendered turn. `kind` distinguishes plain replies/user turns from an error or an applied-changes confirmation, each styled differently. */
interface DisplayMessage extends ChatMessage {
  readonly kind?: 'error' | 'applied';
}

/** Renders the AI-assisted chat panel: a scrollable transcript plus a composer. */
export function WorkflowStudioChatPanel({ client, graphJson, graph, nodeTypes, onApplyBatch }: WorkflowStudioChatPanelProps) {
  const [messages, setMessages] = useState<DisplayMessage[]>([]);
  const [draft, setDraft] = useState('');
  const [isSending, setIsSending] = useState(false);
  const graphJsonRef = useRef(graphJson);
  graphJsonRef.current = graphJson;
  const graphRef = useRef(graph);
  graphRef.current = graph;
  const nodeTypesRef = useRef(nodeTypes);
  nodeTypesRef.current = nodeTypes;

  /** Sends the current draft as a new user turn, then appends the assistant's real reply (or a surfaced error) once it resolves, applying any valid proposed graph edit. */
  async function handleSend(): Promise<void> {
    const content = draft.trim();
    if (!content || isSending) return;

    const userMessage: DisplayMessage = { role: 'user', content };
    const history = [...messages, userMessage];
    setMessages(history);
    setDraft('');
    setIsSending(true);

    try {
      const availableNodeTypesDescription = describeNodeTypesForPrompt(nodeTypesRef.current);
      const result = await client.sendTurn(graphJsonRef.current, history, availableNodeTypesDescription);
      if (result.kind !== 'replied') {
        setMessages((prev) => [...prev, { role: 'assistant', content: result.message, kind: 'error' }]);
        return;
      }

      const edit = parseAiWorkflowEditBlock(result.content, graphRef.current, nodeTypesRef.current);
      const proseOnly = stripOperationsBlock(result.content).trim();

      setMessages((prev) => {
        const next = [...prev];
        if (proseOnly) {
          next.push({ role: 'assistant', content: proseOnly });
        }
        if (edit.kind === 'invalid') {
          next.push({
            role: 'assistant',
            content: `I proposed a graph change but it didn't check out, so nothing was applied: ${edit.errors.join(' ')}`,
            kind: 'error',
          });
        } else if (edit.kind === 'applicable') {
          next.push({ role: 'assistant', content: edit.summary, kind: 'applied' });
        }
        return next;
      });

      if (edit.kind === 'applicable') {
        onApplyBatch(edit.actions);
      }
    } catch (err) {
      setMessages((prev) => [
        ...prev,
        { role: 'assistant', content: err instanceof Error ? err.message : 'Something went wrong.', kind: 'error' },
      ]);
    } finally {
      setIsSending(false);
    }
  }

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

      <div className="flex-1 min-h-0 overflow-y-auto px-3 py-3 flex flex-col gap-2.5">
        {messages.length === 0 && (
          <p className="text-xs text-ink-soft">
            Ask me to explain this workflow, suggest a node to add, or make a change - I can add, edit, and remove nodes directly.
          </p>
        )}
        {messages.map((message, index) => (
          <div
            key={index}
            className={
              message.role === 'user'
                ? 'self-end max-w-[90%] rounded-md bg-accent text-white px-3 py-2 text-sm'
                : message.kind === 'error'
                  ? 'self-start max-w-[90%] rounded-md border border-danger bg-danger-tint text-danger px-3 py-2 text-sm'
                  : message.kind === 'applied'
                    ? 'self-start max-w-[90%] rounded-md border border-success bg-success-tint text-success px-3 py-2 text-xs font-medium flex items-center gap-1.5'
                    : 'self-start max-w-[90%] rounded-md bg-surface-2 text-ink px-3 py-2 text-sm whitespace-pre-wrap'
            }
          >
            {message.kind === 'applied' && <IconCheck size={13} className="flex-shrink-0" />}
            {message.content}
          </div>
        ))}
        {isSending && <p className="text-xs text-ink-soft self-start">Thinking…</p>}
      </div>

      <form
        className="flex flex-shrink-0 items-end gap-2 p-2.5 border-t border-line"
        onSubmit={(e) => {
          e.preventDefault();
          void handleSend();
        }}
      >
        <textarea
          value={draft}
          onChange={(e) => setDraft(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.shiftKey) {
              e.preventDefault();
              void handleSend();
            }
          }}
          placeholder="Ask about this workflow…"
          rows={2}
          className="field-input flex-1 resize-none text-sm"
        />
        <button type="submit" disabled={isSending || !draft.trim()} className="btn-primary px-3 py-2 text-sm disabled:opacity-50">
          Send
        </button>
      </form>
    </div>
  );
}

/** Removes the fenced ```workflow-operations block (if any) from the displayed text - the user sees the model's prose explanation, never the raw JSON it used to propose a change. */
function stripOperationsBlock(replyText: string): string {
  return replyText.replace(/```workflow-operations\s*[\s\S]*?```/i, '').trim();
}
