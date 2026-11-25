/**
 * File: StatusBadge.tsx
 * Renders a run or approval status pill by looking the status up in `StatusBadgeRegistry` --
 * this component itself contains zero knowledge of what "Paused" or "Completed" mean; extending
 * status coverage never requires touching this file (OCP).
 *
 * Updated 2026-11-24 (polish part 3): the success tone leads with a check and the warning tone with a clock (decorative; the label stays), so state reads by shape as well as colour.
 * Updated 2026-11-11 (build-console-brand): in light mode the accent (Running) and the danger tone are both red,
 * so a danger status (Failed, Rejected) shows a cross mark instead of the plain dot; the shape, not only the
 * colour, tells a failure from a running run.
 */
import { APPROVAL_STATUS_BADGES, RUN_STATUS_BADGES, TONE_CLASSES, type StatusBadgeEntry } from './StatusBadgeRegistry';
import { IconCheck, IconClock } from './icons';
import type { ApprovalTaskStatus, RunStatus } from '@/shared/api/types';

/** Renders a run's lifecycle status as a colored pill. */
export function RunStatusBadge({ status }: { status: RunStatus }) {
  return <BadgePill entry={RUN_STATUS_BADGES[status]} />;
}

/** Renders an approval task's status as a colored pill. */
export function ApprovalStatusBadge({ status }: { status: ApprovalTaskStatus }) {
  return <BadgePill entry={APPROVAL_STATUS_BADGES[status]} />;
}

/**
 * The shared pill rendering shared by both badge components above.
 * Steps: 1. Look up the tone classes. 2. Lead with a cross for the danger tone, otherwise the (optionally pulsing) dot. 3. Add the label.
 */
function BadgePill({ entry }: { entry: StatusBadgeEntry }) {
  return (
    <span
      className={`inline-flex items-center gap-1.5 rounded-sm px-2 py-0.5 text-xs font-medium ${TONE_CLASSES[entry.tone]}`}
    >
      {entry.tone === 'danger' ? (
        <svg width="8" height="8" viewBox="0 0 8 8" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round">
          <path d="M1 1l6 6M7 1 1 7" />
        </svg>
      ) : entry.tone === 'success' ? (
        <IconCheck size={11} aria-hidden="true" />
      ) : entry.tone === 'warning' ? (
        <IconClock size={11} aria-hidden="true" />
      ) : (
      <span
        className={`h-1.5 w-1.5 rounded-full bg-current ${entry.pulse ? 'motion-safe:animate-pulse' : ''}`}
        aria-hidden="true"
      />
      )}
      {entry.label}
    </span>
  );
}
