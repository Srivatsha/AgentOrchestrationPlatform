/**
 * File: useWaitingApproval.ts
 * Reads the real approval task a paused run waits on, so the run page can name the real assignee and
 * step instead of a raw rule. Only users holding the approval-resolve permission ask (UX only, the server decides); for
 * anyone else, or when the read fails, it returns null and the caller falls back to the timeline's rule.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { useCanUseApprovals } from '@/features/auth/approvalAccess';
import type { ApprovalTask } from '@/shared/api/types';

/**
 * Loads the task a run is waiting on.
 * @param approvalTaskId The task id from the run's timeline, or undefined when none is pending.
 * @returns The task, or null when there is none, the user cannot read it, or the read failed.
 * @remarks
 * Steps:
 * 1. Do nothing without a task id or without the approval-resolve permission.
 * 2. Call `getTask` once per task id; a failure leaves null (the page keeps its fallback wording).
 */
export function useWaitingApproval(approvalTaskId: string | undefined): ApprovalTask | null {
  const { approvalClient } = useClients();
  const allowed = useCanUseApprovals();
  const [task, setTask] = useState<ApprovalTask | null>(null);

  useEffect(() => {
    if (!approvalTaskId || !allowed) {
      setTask(null);
      return;
    }
    let cancelled = false;
    approvalClient
      .getTask(approvalTaskId)
      .then((d) => {
        if (!cancelled) setTask(d.task);
      })
      .catch(() => {
        if (!cancelled) setTask(null);
      });
    return () => {
      cancelled = true;
    };
  }, [approvalClient, approvalTaskId, allowed]);

  return task;
}
