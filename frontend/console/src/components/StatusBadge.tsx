/**
 * File: StatusBadge.tsx
 * Renders a run or approval status pill by looking the status up in `StatusBadgeRegistry` --
 * this component itself contains zero knowledge of what "Paused" or "Completed" mean; extending
 * status coverage never requires touching this file (OCP).
 */
import { APPROVAL_STATUS_BADGES, RUN_STATUS_BADGES, TONE_CLASSES, type StatusBadgeEntry } from './StatusBadgeRegistry';
import type { ApprovalTaskStatus, RunStatus } from '../api/types';

/** Renders a run's lifecycle status as a colored pill. */
export function RunStatusBadge({ status }: { status: RunStatus }) {
  return <BadgePill entry={RUN_STATUS_BADGES[status]} />;
}

/** Renders an approval task's status as a colored pill. */
export function ApprovalStatusBadge({ status }: { status: ApprovalTaskStatus }) {
  return <BadgePill entry={APPROVAL_STATUS_BADGES[status]} />;
}

/** The shared pill rendering shared by both badge components above. */
function BadgePill({ entry }: { entry: StatusBadgeEntry }) {
  return (
    <span
      className={`inline-flex items-center gap-1.5 rounded-sm px-2 py-0.5 text-xs font-medium ${TONE_CLASSES[entry.tone]}`}
    >
      <span
        className={`h-1.5 w-1.5 rounded-full bg-current ${entry.pulse ? 'motion-safe:animate-pulse' : ''}`}
        aria-hidden="true"
      />
      {entry.label}
    </span>
  );
}
