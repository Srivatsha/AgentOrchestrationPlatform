// File: chatParticipants.ts
// Human labels for the people a chat session involves (its owner in the session switcher, share
// candidates in the share dialog). The Gateway exposes no tenant user-directory endpoint - project
// members come back as bare user ids and /session/me resolves only the CALLER's own display name -
// so other people are labelled by a stable short id rather than a fabricated name. The caller is
// shown as "You". When a directory endpoint exists, only this function needs to learn about it.

/** Label for `userId`: "You" for the signed-in user, a resolved name if one is known, else "Member ab12cd34". */
export function labelForUser(userId: string, currentUserId: string | null, knownNames: Readonly<Record<string, string>> = {}): string {
  if (currentUserId && userId.toLowerCase() === currentUserId.toLowerCase()) return 'You';
  return knownNames[userId] ?? `Member ${userId.slice(0, 8)}`;
}
