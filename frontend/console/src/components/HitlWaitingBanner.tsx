/**
 * File: HitlWaitingBanner.tsx
 * The AX requirement this file exists to satisfy: a paused HITL run is not "stuck" or ambiguous in the
 * UI. It is visibly waiting on a specific assignee, at a specific step, with the SLA deadline shown.
 * The Run Detail page renders this above the fold whenever the timeline carries a pending approval.
 * The assignee and step are the real ones (the role name or the person's display name, and the node's
 * display name) when the task could be read, else the wording the timeline's own rule allows.
 */
import { Link } from 'react-router-dom';
import { formatDueIn } from './approvalFormat';

/** Props for the waiting banner. */
export interface HitlWaitingBannerProps {
  /** Who the run waits on, already worded ("role Approver" or a person's name). */
  assignee: string;
  /** The approval step's display name (or its id when no name is known). */
  stepName: string;
  /** The SLA deadline. */
  slaDeadline: Date;
  /** Whether to offer the link to the inbox (hidden for roles that cannot use approvals). */
  showInboxLink: boolean;
  /** The current time in epoch milliseconds, so the countdown follows the page's own clock. */
  nowMs: number;
}

/**
 * A prominent "waiting on a person" banner for a paused run.
 * @param props Assignee, step, deadline, inbox-link flag and clock.
 * @returns The banner element, with `data-testid="run-waiting-approval"`.
 */
export function HitlWaitingBanner({ assignee, stepName, slaDeadline, showInboxLink, nowMs }: HitlWaitingBannerProps) {
  const due = formatDueIn(slaDeadline, nowMs);

  return (
    <div
      role="status"
      data-testid="run-waiting-approval"
      className="flex items-start gap-3 rounded-md border border-warning bg-warning-tint px-4 py-3 text-ink"
    >
      <span aria-hidden="true" className="mt-1 h-2.5 w-2.5 flex-none rounded-full bg-warning motion-safe:animate-pulse" />
      <div className="flex flex-col gap-0.5">
        <p className="text-sm font-medium">
          Paused. Waiting on <span className="font-semibold">{assignee}</span> to approve at step{' '}
          <span className="font-semibold">{stepName}</span>.
        </p>
        <p className={`text-xs font-medium ${due.overdue ? 'text-danger' : 'text-warning'}`}>
          SLA {due.text} ({slaDeadline.toLocaleString()})
        </p>
        {showInboxLink && (
          <Link to="/approvals" className="text-xs text-accent underline">
            Open the approvals inbox
          </Link>
        )}
      </div>
    </div>
  );
}
