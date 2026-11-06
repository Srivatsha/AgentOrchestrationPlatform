// File: ShareSessionDialog.tsx
// Owner-only dialog to share the open chat session with teammates and revoke that access.
// Candidates are the project's members (GET /api/v1/projects/{id}/members) - the people who can
// plausibly collaborate on this workflow - minus the owner. Anyone already holding a share who is
// no longer a project member is still listed so the owner can always revoke them. Each row shows
// its real state (Shared / Not shared) and a single toggle button; failures surface inline rather
// than silently leaving the UI out of sync with the server.

import { useEffect, useState } from 'react';
import { Dialog } from '../../../components/Dialog';
import type { IProjectClient } from '../../../api/IProjectClient';
import type { IChatSessionsClient } from '../../api/chatSessionsClient';
import { labelForUser, useMemberNames } from './chatParticipants';

interface ShareSessionDialogProps {
  readonly sessionsClient: IChatSessionsClient;
  readonly projectClient: IProjectClient;
  readonly sessionId: string;
  readonly projectId: string | null;
  readonly currentUserId: string | null;
  /** Users the session is currently shared with. */
  readonly sharedWithUserIds: readonly string[];
  /** Called after a successful share/revoke so the parent re-reads the session. */
  onChanged(): void;
  onClose(): void;
}

/** Renders the share dialog. */
export function ShareSessionDialog({
  sessionsClient,
  projectClient,
  sessionId,
  projectId,
  currentUserId,
  sharedWithUserIds,
  onChanged,
  onClose,
}: ShareSessionDialogProps) {
  // Real names for share candidates once the tenant directory has loaded.
  useMemberNames();
  const [memberIds, setMemberIds] = useState<readonly string[] | null>(projectId ? null : []);
  const [shared, setShared] = useState<ReadonlySet<string>>(new Set(sharedWithUserIds));
  const [busyUserId, setBusyUserId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!projectId) return;
    let cancelled = false;
    projectClient
      .listMembers(projectId)
      .then((members) => {
        if (!cancelled) setMemberIds(members.map((m) => m.userId));
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setMemberIds([]);
          setError(err instanceof Error ? err.message : 'Could not load project members.');
        }
      });
    return () => {
      cancelled = true;
    };
  }, [projectClient, projectId]);

  const isSelf = (id: string): boolean => !!currentUserId && id.toLowerCase() === currentUserId.toLowerCase();
  const candidates = Array.from(new Set([...(memberIds ?? []), ...shared])).filter((id) => !isSelf(id));

  /** Shares the chat with a person or revokes it, whichever applies now, and refreshes from the server. */
  async function toggle(userId: string): Promise<void> {
    setBusyUserId(userId);
    setError(null);
    try {
      if (shared.has(userId)) {
        await sessionsClient.revokeShare(sessionId, userId);
        setShared((prev) => new Set([...prev].filter((id) => id !== userId)));
      } else {
        await sessionsClient.shareSession(sessionId, userId);
        setShared((prev) => new Set([...prev, userId]));
      }
      onChanged();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not update sharing.');
    } finally {
      setBusyUserId(null);
    }
  }

  return (
    <Dialog title="Share this chat" onClose={onClose}>
      <p className="mb-3 text-xs text-ink-soft">
        People you share with can read this conversation and continue it. You can revoke access at any time.
      </p>
      {!projectId && <p className="text-sm text-ink-soft">Select a project to share this chat with its members.</p>}
      {projectId && memberIds === null && <p className="text-sm text-ink-soft">Loading project members…</p>}
      {memberIds !== null && projectId && candidates.length === 0 && (
        <p className="text-sm text-ink-soft">This project has no other members to share with.</p>
      )}
      <ul className="flex flex-col gap-1.5" data-testid="share-candidates">
        {candidates.map((userId) => {
          const isShared = shared.has(userId);
          return (
            <li key={userId} className="flex items-center justify-between gap-2 rounded-sm border border-line px-2.5 py-1.5">
              <div className="min-w-0">
                <p className="truncate text-sm text-ink">{labelForUser(userId, currentUserId)}</p>
                <p className="text-[11px] text-ink-muted">{isShared ? 'Shared' : 'Not shared'}</p>
              </div>
              <button
                type="button"
                className={`${isShared ? 'btn-secondary' : 'btn-primary'} px-2.5 py-1 text-xs disabled:opacity-50`}
                disabled={busyUserId !== null}
                onClick={() => void toggle(userId)}
                aria-label={`${isShared ? 'Revoke access for' : 'Share with'} ${labelForUser(userId, currentUserId)}`}
              >
                {isShared ? 'Revoke' : 'Share'}
              </button>
            </li>
          );
        })}
      </ul>
      {error && (
        <p role="alert" className="mt-3 text-xs text-danger">
          {error}
        </p>
      )}
    </Dialog>
  );
}
