/**
 * File: approvalFormat.ts
 * Small display helpers shared by the approval inbox tables, the decision dialog and the run's
 * waiting banner, so "due in 2h 5m", "overdue by 10m" and "Claims v3" read the same everywhere.
 */
import type { ApprovalTask } from '@/shared/api/types';

/**
 * Words the time left until an SLA deadline.
 * @param slaDueAt The deadline.
 * @param nowMs The current time in epoch milliseconds (passed in so callers and tests control it).
 * @returns The text ("due in 2h 5m" or "overdue by 10m") and whether the deadline has passed.
 * @remarks
 * Steps:
 * 1. Take the whole minutes between now and the deadline; negative means overdue.
 * 2. Split the absolute value into hours and minutes and drop the hours when zero.
 */
export function formatDueIn(slaDueAt: Date, nowMs: number = Date.now()): { text: string; overdue: boolean } {
  const minutes = Math.round((slaDueAt.getTime() - nowMs) / 60_000);
  const overdue = minutes < 0;
  const abs = Math.abs(minutes);
  const hours = Math.floor(abs / 60);
  const span = hours > 0 ? `${hours}h ${abs % 60}m` : `${abs % 60}m`;
  return { text: overdue ? `overdue by ${span}` : `due in ${span}`, overdue };
}

/**
 * Names the workflow a task belongs to.
 * @param task The task.
 * @returns "Name vN", or "Name" when no version is known, or "Unknown workflow" when the run's
 * workflow is not known (for example it was deleted).
 */
export function workflowLabel(task: ApprovalTask): string {
  if (!task.workflowName) return 'Unknown workflow';
  return task.workflowVersionNumber == null ? task.workflowName : `${task.workflowName} v${task.workflowVersionNumber}`;
}

/**
 * Words who a task waits on.
 * @param task The task.
 * @returns "role Approver" for a role, or the person's display name for a user.
 */
export function assigneeLabel(task: Pick<ApprovalTask, 'assigneeKind' | 'assignee'>): string {
  return task.assigneeKind === 'role' ? `role ${task.assignee}` : task.assignee;
}

/**
 * Words how a closed task ended.
 * @param task A resolved or cancelled task.
 * @returns "Approved", "Rejected", or "Closed with the run" when no decision was recorded
 * (the run was cancelled while the task was open).
 */
export function outcomeLabel(task: Pick<ApprovalTask, 'decision' | 'status'>): string {
  if (task.decision) return task.decision;
  return task.status === 'Cancelled' ? 'Closed with the run' : 'Resolved';
}

/**
 * Words an assignee rule from a run's timeline when the real name could not be read.
 * @param rule The raw rule: "role:Name" or "user:<id>".
 * @returns "role Name" for a role, "a named person" for a user (the id is never shown as if it were a name),
 * or the raw text for a rule in a form this does not know.
 */
export function assigneeFromRule(rule: string): string {
  const [kind, ...rest] = rule.split(':');
  const identifier = rest.join(':');
  if (kind === 'role' && identifier) return `role ${identifier}`;
  if (kind === 'user') return 'a named person';
  return rule;
}
