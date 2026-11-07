/**
 * File: useWaitingApproval.ts
 * Reads the real approval task a paused run waits on, so the run page can name the real assignee and
 * step instead of a raw rule. Only roles that can use approvals ask (UX only, the server decides); for
 * anyone else, or when the read fails, it returns null and the caller falls back to the timeline's rule.
 */
import { useContext, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { AuthContext } from '../auth/AuthContext';
import { canUseApprovals } from '../auth/approvalAccess';
import type { ApprovalTask } from '../api/types';

/**
 * Loads the task a run is waiting on.
 * @param approvalTaskId The task id from the run's timeline, or undefined when none is pending.
 * @returns The task, or null when there is none, the role cannot read it, or the read failed.
 * @remarks
 * Steps:
 * 1. Do nothing without a task id or without a session whose role can use approvals.
 * 2. Call `getTask` once per task id; a failure leaves null (the page keeps its fallback wording).
 */
export function useWaitingApproval(approvalTaskId: string | undefined): ApprovalTask | null {
  const { approvalClient } = useClients();
  const role = useContext(AuthContext)?.session?.role;
  const allowed = canUseApprovals(role);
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
