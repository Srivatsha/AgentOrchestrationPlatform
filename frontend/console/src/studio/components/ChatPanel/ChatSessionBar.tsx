// File: ChatSessionBar.tsx
// The session strip under the chat panel's header: a switcher listing the chats the signed-in
// user owns plus those shared with them (shared ones are labelled with their owner), a "New chat"
// button, and - for the owner of the open session only - a Share button. Presentation only; the
// panel owns state and the hook owns fetching.

import { IconPersonas, IconPlus } from '../../../components/icons';
import type { ChatSessionSummary } from '../../api/chatSessionsClient';
import { labelForUser, useMemberNames } from './chatParticipants';

interface ChatSessionBarProps {
  readonly sessions: readonly ChatSessionSummary[];
  readonly activeSessionId: string | null;
  readonly currentUserId: string | null;
  /** True when the open session is owned by the signed-in user (only owners may share). */
  readonly canShare: boolean;
  readonly disabled: boolean;
  onSelect(sessionId: string): void;
  onNewChat(): void;
  onShare(): void;
}

/** Option text for one session: its title, plus "(shared by X)" when it is not the caller's own. */
export function sessionOptionLabel(session: ChatSessionSummary, currentUserId: string | null): string {
  return session.isOwner ? session.title : `${session.title} (shared by ${labelForUser(session.ownerUserId, currentUserId)})`;
}

/** Renders the switcher, New chat and Share controls. */
export function ChatSessionBar({ sessions, activeSessionId, currentUserId, canShare, disabled, onSelect, onNewChat, onShare }: ChatSessionBarProps) {
  // Subscribes to the tenant member directory so "shared by" labels upgrade from a short id to a real name once it loads.
  useMemberNames();
  return (
    <div className="flex flex-shrink-0 items-center gap-1.5 px-3 py-1.5 border-b border-line">
      <select
        aria-label="Chat session"
        className="field-input min-w-0 flex-1 py-1 text-xs"
        value={activeSessionId ?? ''}
        disabled={disabled || sessions.length === 0}
        onChange={(e) => onSelect(e.target.value)}
      >
        {sessions.map((session) => (
          <option key={session.sessionId} value={session.sessionId}>
            {sessionOptionLabel(session, currentUserId)}
          </option>
        ))}
      </select>
      <button type="button" className="btn-secondary px-2 py-1 text-xs" onClick={onNewChat} disabled={disabled} aria-label="New chat" title="New chat">
        <IconPlus size={13} />
      </button>
      {canShare && (
        <button type="button" className="btn-secondary px-2 py-1 text-xs" onClick={onShare} disabled={disabled} aria-label="Share this chat" title="Share this chat">
          <IconPersonas size={13} />
        </button>
      )}
    </div>
  );
}
