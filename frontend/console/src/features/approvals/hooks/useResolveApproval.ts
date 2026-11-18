/**
 * File: useResolveApproval.ts
 * Owns the optimistic-UI / 409-race reconciliation for resolving one approval task. Kept
 * separate from `useApprovalTasks` (SRP) because listing and resolving are different concerns
 * with different failure modes -- a list fetch failing is just an empty-with-error state, but a
 * resolve failing after the UI already optimistically marked a task "Resolved" requires rolling
 * that specific row back.
 */
import { useCallback, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ApprovalDecision, ApprovalTask } from '@/shared/api/types';
import type { Dispatch, SetStateAction } from 'react';

/** Per-task outcome state, so a list of many tasks can show one row as "already handled" while
 * another is mid-flight, without a single app-wide error wiping every row's state. */
export interface ResolveOutcome {
  status: 'pending' | 'in-flight' | 'resolved' | 'already-handled' | 'forbidden' | 'not-found' | 'failed';
  message?: string;
}

/**
 * Resolves approval tasks with optimistic UI, reconciled against the server's authoritative
 * response -- including the 409-already-resolved race the spec explicitly calls out.
 * @param setTasks The list-state setter from `useApprovalTasks`, used to optimistically flip a
 * task's status and to roll it back on a genuine (non-race) failure.
 * @returns A `resolve` function and a per-task outcome map for rendering inline feedback.
 */
export function useResolveApproval(setTasks: Dispatch<SetStateAction<ApprovalTask[]>>) {
  const { approvalClient } = useClients();
  const [outcomes, setOutcomes] = useState<Record<string, ResolveOutcome>>({});

  const resolve = useCallback(
    async (taskId: string, decision: ApprovalDecision, comment?: string) => {
      setOutcomes((prev) => ({ ...prev, [taskId]: { status: 'in-flight' } }));

      // Optimistic update: the task reads as resolved immediately. If the server disagrees
      // (already resolved by someone else, or a genuine failure), the branches below reconcile.
      setTasks((prev) => prev.map((t) => (t.taskId === taskId ? { ...t, status: 'Resolved' } : t)));

      try {
        await approvalClient.resolve(taskId, decision, comment);
        setOutcomes((prev) => ({ ...prev, [taskId]: { status: 'resolved' } }));
      } catch (err) {
        const apiError = err instanceof ApiError ? err : new ApiError('Failed to resolve task.', null, 'unknown');

        if (apiError.kind === 'already-resolved') {
          // This is the expected race from §1's own doc comment, not a failure: someone else (or
          // this same user in another tab) resolved it first. The optimistic "Resolved" state was
          // actually correct, just not because of THIS request -- leave it resolved, but label it
          // distinctly so the user understands why their click didn't "do" anything.
          setOutcomes((prev) => ({
            ...prev,
            [taskId]: { status: 'already-handled', message: 'This task was already resolved by someone else.' },
          }));
          return;
        }

        // A genuine failure: roll the optimistic update back to Pending so the UI doesn't lie
        // about a resolution that never actually happened.
        // 403 and 404 get their own states with plain wording; anything else shows the server's message.
        setTasks((prev) => prev.map((t) => (t.taskId === taskId ? { ...t, status: 'Pending' } : t)));
        if (apiError.kind === 'forbidden') {
          setOutcomes((prev) => ({
            ...prev,
            [taskId]: { status: 'forbidden', message: 'You are not allowed to decide this approval. It is assigned to someone else.' },
          }));
          return;
        }
        if (apiError.kind === 'not-found') {
          setOutcomes((prev) => ({
            ...prev,
            [taskId]: { status: 'not-found', message: 'This approval no longer exists. Refresh the list.' },
          }));
          return;
        }
        setOutcomes((prev) => ({ ...prev, [taskId]: { status: 'failed', message: apiError.message } }));
      }
    },
    [approvalClient, setTasks],
  );

  return { resolve, outcomes };
}
