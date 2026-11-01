// File: WorkflowStudioChatPanel.tsx
// The right pane of Workflow Studio's VS-Code-style layout - a chat window for AI-assisted
// workflow editing, per the user's own spec ("right pane - AI assisted chat window to edit the
// workflows"). Calls the real POST /api/v1/workflow-studio/chat endpoint via
// HttpWorkflowStudioChatClient; today's real outcome in this environment is an honest error
// ("No API key configured for provider 'anthropic'"), surfaced as a chat-bubble-styled error
// message rather than hidden or faked - see WorkflowStudioChatController.cs's own header for why.

import { useRef, useState } from 'react';
import { IconSparkles } from '../../../components/icons';
import type { ChatMessage, IWorkflowStudioChatClient } from '../../api/workflowStudioChatClient';

interface WorkflowStudioChatPanelProps {
  /** The chat client - injected so tests can supply a fake. */
  client: IWorkflowStudioChatClient;
  /** The current graph, serialized once per send (not per keystroke) to ground the assistant's reply. */
  graphJson: string;
}

/** One rendered turn, with an optional error flag for a failed assistant reply. */
interface DisplayMessage extends ChatMessage {
  readonly isError?: boolean;
}

/** Renders the AI-assisted chat panel: a scrollable transcript plus a composer. */
export function WorkflowStudioChatPanel({ client, graphJson }: WorkflowStudioChatPanelProps) {
  const [messages, setMessages] = useState<DisplayMessage[]>([]);
  const [draft, setDraft] = useState('');
  const [isSending, setIsSending] = useState(false);
  const graphJsonRef = useRef(graphJson);
  graphJsonRef.current = graphJson;

  /** Sends the current draft as a new user turn, then appends the assistant's real reply (or a surfaced error) once it resolves. */
  async function handleSend(): Promise<void> {
    const content = draft.trim();
    if (!content || isSending) return;

    const userMessage: DisplayMessage = { role: 'user', content };
    const history = [...messages, userMessage];
    setMessages(history);
    setDraft('');
    setIsSending(true);

    try {
      const result = await client.sendTurn(graphJsonRef.current, history);
      if (result.kind === 'replied') {
        setMessages((prev) => [...prev, { role: 'assistant', content: result.content }]);
      } else {
        setMessages((prev) => [...prev, { role: 'assistant', content: result.message, isError: true }]);
      }
    } catch (err) {
      setMessages((prev) => [
        ...prev,
        { role: 'assistant', content: err instanceof Error ? err.message : 'Something went wrong.', isError: true },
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
            Ask me to explain this workflow, suggest a node to add, or review it for issues.
          </p>
        )}
        {messages.map((message, index) => (
          <div
            key={index}
            className={
              message.role === 'user'
                ? 'self-end max-w-[90%] rounded-md bg-accent text-white px-3 py-2 text-sm'
                : message.isError
                  ? 'self-start max-w-[90%] rounded-md border border-danger bg-danger-tint text-danger px-3 py-2 text-sm'
                  : 'self-start max-w-[90%] rounded-md bg-surface-2 text-ink px-3 py-2 text-sm whitespace-pre-wrap'
            }
          >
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
