/**
 * File: HitlWaitingBanner.tsx
 * The AX requirement this file exists to satisfy, verbatim from this chunk's brief: "A paused
 * HITL run is not 'stuck' or ambiguous in the UI -- it's visibly, unambiguously waiting on a
 * specific person for a specific reason, with the SLA deadline shown, not buried." A bare
 * "Paused" badge on the timeline is not enough on its own; this banner is what a Run Detail page
 * renders above the fold whenever a pending approval task is found for that run.
 */
import type { ApprovalTask } from '../api/types';

/** Minutes remaining until `slaDueAt`, or a negative number if already overdue. */
function minutesUntil(date: Date): number {
  return Math.round((date.getTime() - Date.now()) / 60_000);
}

/** Renders a human-readable "due in Xh Ym" / "overdue by Xh Ym" string. */
function formatDueIn(slaDueAt: Date): { text: string; overdue: boolean } {
  const minutes = minutesUntil(slaDueAt);
  const overdue = minutes < 0;
  const abs = Math.abs(minutes);
  const hours = Math.floor(abs / 60);
  const mins = abs % 60;
  const span = hours > 0 ? `${hours}h ${mins}m` : `${mins}m`;
  return { text: overdue ? `overdue by ${span}` : `due in ${span}`, overdue };
}

/**
 * A prominent, unambiguous "waiting on a human" banner for a paused run.
 * @param task The pending approval task blocking this run.
 */
export function HitlWaitingBanner({ task }: { task: ApprovalTask }) {
  const due = task.slaDueAt ? formatDueIn(task.slaDueAt) : null;

  return (
    <div
      role="status"
      className="flex items-start gap-3 rounded-md border border-warning bg-warning-tint px-4 py-3 text-ink"
    >
      <span aria-hidden="true" className="mt-0.5 h-2.5 w-2.5 flex-none rounded-full bg-warning motion-safe:animate-pulse" />
      <div className="flex flex-col gap-0.5">
        <p className="font-medium text-sm">
          Waiting on <span className="font-semibold">{task.assignee}</span>
        </p>
        <p className="text-sm text-ink-soft">{task.reason}</p>
        {due && (
          <p className={`text-xs font-medium ${due.overdue ? 'text-danger' : 'text-warning'}`}>
            SLA {due.text} ({task.slaDueAt!.toLocaleString()})
          </p>
        )}
      </div>
    </div>
  );
}
