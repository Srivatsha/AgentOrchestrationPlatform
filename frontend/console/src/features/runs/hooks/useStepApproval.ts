/**
 * File: useStepApproval.ts
 * Reads the approval behind one approval step of a run, for the step details drawer: assignee, SLA, and,
 * once decided, the decision, resolver and comment. A task the run is still paused on is read by id (which
 * also returns what the preceding step produced, redacted and shortened by the Gateway); a decided task is
 * found in the resolved inbox by run id and node id. Only people allowed to use approvals ask (UX only: the
 * server decides); for anyone else, or when a read fails, it reports `unavailable` and the drawer falls
 * back to what the run timeline itself says.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ApprovalTask } from '@/shared/api/types';

/** How many resolved tasks to scan for a decided step; the Gateway allows at most 200. */
const RESOLVED_SCAN_LIMIT = 200;

/** What the drawer shows for an approval step. */
export type StepApprovalState =
  | { status: 'idle' }
  | { status: 'loading' }
  | { status: 'unavailable' }
  | { status: 'ready'; task: ApprovalTask; precedingOutputJson: string | null; truncated: boolean };

/**
 * Loads the approval task for one approval step.
 * @param runId The run.
 * @param nodeId The approval node, or null when the selected step is not an approval.
 * @param pendingTaskId The task the run is paused on (from the timeline), when it belongs to this node.
 * @param allowed Whether the viewer may use approvals.
 * @returns The lookup state: idle, loading, unavailable or ready with the task.
 * @remarks
 * Steps:
 * 1. Do nothing (idle) when no approval node is selected; report unavailable when the viewer may not use approvals.
 * 2. With a pending task id, read the task by id (task, preceding output, truncation flag).
 * 3. Otherwise scan the resolved inbox for this run and node, newest first.
 * 4. A failed read or a missing task is unavailable, never an error screen; a late answer for another step is dropped.
 */
export function useStepApproval(runId: string, nodeId: string | null, pendingTaskId: string | null, allowed: boolean): StepApprovalState {
  const { approvalClient } = useClients();
  const [state, setState] = useState<StepApprovalState>({ status: 'idle' });

  useEffect(() => {
    if (!nodeId) {
      setState({ status: 'idle' });
      return;
    }
    if (!allowed) {
      setState({ status: 'unavailable' });
      return;
    }
    let cancelled = false;
    setState({ status: 'loading' });
    const read: Promise<StepApprovalState> = pendingTaskId
      ? approvalClient.getTask(pendingTaskId).then((d) => ({ status: 'ready' as const, task: d.task, precedingOutputJson: d.precedingOutputJson, truncated: d.truncated }))
      : approvalClient.listResolvedTasks(RESOLVED_SCAN_LIMIT).then((tasks): StepApprovalState => {
          const task = tasks.find((t) => t.runId === runId && t.nodeId === nodeId);
          return task ? { status: 'ready', task, precedingOutputJson: null, truncated: false } : { status: 'unavailable' };
        });
    read
      .then((next) => {
        if (!cancelled) setState(next);
      })
      .catch(() => {
        if (!cancelled) setState({ status: 'unavailable' });
      });
    return () => {
      cancelled = true;
    };
  }, [approvalClient, runId, nodeId, pendingTaskId, allowed]);

  return state;
}
