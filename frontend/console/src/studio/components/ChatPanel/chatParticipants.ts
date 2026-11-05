// File: chatParticipants.ts
// Human labels for the people a chat session involves (its owner in the session switcher, share
// candidates in the share dialog). Names come from the tenant-scoped member directory
// (GET /api/v1/workflow-studio/directory/members: id + display name only, never other tenants' users),
// loaded once and cached at module level so every label in the app resolves from one place. Until the
// directory has loaded - or for an id that is not a member of this tenant - the label falls back to the
// stable short id ("Member ab12cd34") rather than a fabricated name. The caller is always "You".

import { useEffect, useSyncExternalStore } from 'react';
import { HttpCollaborationClient, type ICollaborationClient } from '../../api/collaborationClient';

let names: Readonly<Record<string, string>> = {};
let loadPromise: Promise<void> | null = null;
const listeners = new Set<() => void>();

/** Registers a listener for changes to the shared name cache, in the form useSyncExternalStore expects. */
function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** Replaces the cached directory (lower-cased ids) and notifies subscribed components. */
export function setKnownMemberNames(members: ReadonlyArray<{ userId: string; displayName: string }>): void {
  names = Object.fromEntries(members.map((m) => [m.userId.toLowerCase(), m.displayName]));
  listeners.forEach((l) => l());
}

/** Clears the cache (sign-out / tests) so the next hook use reloads. */
export function resetKnownMemberNames(): void {
  names = {};
  loadPromise = null;
  listeners.forEach((l) => l());
}

/** Loads the directory once per page session; a failure is non-fatal (labels keep the short-id fallback) and retried on next mount. */
export function loadMemberDirectory(client: ICollaborationClient = new HttpCollaborationClient()): Promise<void> {
  if (!loadPromise) {
    loadPromise = client
      .listMembers()
      .then(setKnownMemberNames)
      .catch(() => {
        loadPromise = null;
      });
  }
  return loadPromise;
}

/** Hook: triggers the one-time directory load and re-renders the caller when names arrive. Returns the id -> name map. */
export function useMemberNames(): Readonly<Record<string, string>> {
  useEffect(() => {
    void loadMemberDirectory();
  }, []);
  return useSyncExternalStore(subscribe, () => names);
}

/** Label for `userId`: "You" for the signed-in user, the directory name if known, else "Member ab12cd34". */
export function labelForUser(userId: string, currentUserId: string | null, knownNames: Readonly<Record<string, string>> = names): string {
  if (currentUserId && userId.toLowerCase() === currentUserId.toLowerCase()) return 'You';
  return knownNames[userId.toLowerCase()] ?? knownNames[userId] ?? `Member ${userId.slice(0, 8)}`;
}
