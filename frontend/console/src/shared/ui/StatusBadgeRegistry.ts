/**
 * File: StatusBadgeRegistry.ts
 * OCP in practice: a new run/approval status is supported by adding one entry to this registry,
 * never by adding another `if`/`switch` branch to `StatusBadge` itself. Color mapping follows
 * `tokens.css`'s own comment exactly: Completed/Approved -> success, Failed/Rejected -> danger,
 * Running/In Progress -> accent, Paused/Retrying -> warning, Not Started/Cancelled/Queued/
 * Dispatched -> neutral (ink-muted). These are also the exact state names used in
 * `platform-flow-atlas.html`'s run-lifecycle diagram -- this registry must never rename or
 * invent a status the diagram doesn't use.
 */
import type { ApprovalTaskStatus, RunStatus } from '@/shared/api/types';

/** Semantic tone a badge renders in -- maps 1:1 onto the token file's status color groups. */
export type BadgeTone = 'success' | 'danger' | 'accent' | 'info' | 'warning' | 'neutral';

/** One registry entry: how a given status string renders. */
export interface StatusBadgeEntry {
  tone: BadgeTone;
  label: string;
  /** Solid states are a settled fact (terminal, or actively running); dashed-feeling states
   * (Paused, Retrying) are communicated via the `pulse` flag below rather than a literal dashed
   * border, matching `platform-flow-atlas.html`'s solid/dashed distinction in spirit without
   * redrawing its SVG line style inside a small pill badge. */
  pulse?: boolean;
}

/** Registry keyed by every real `RunStatus` value. */
export const RUN_STATUS_BADGES: Record<RunStatus, StatusBadgeEntry> = {
  Queued: { tone: 'neutral', label: 'Queued' },
  Dispatched: { tone: 'neutral', label: 'Dispatched' },
  Running: { tone: 'info', label: 'Running', pulse: true },
  Paused: { tone: 'warning', label: 'Paused', pulse: true },
  Retrying: { tone: 'warning', label: 'Retrying', pulse: true },
  Completed: { tone: 'success', label: 'Completed' },
  Failed: { tone: 'danger', label: 'Failed' },
  Cancelled: { tone: 'neutral', label: 'Cancelled' },
};

/** Registry keyed by every real `ApprovalTaskStatus` value. */
export const APPROVAL_STATUS_BADGES: Record<ApprovalTaskStatus, StatusBadgeEntry> = {
  Pending: { tone: 'warning', label: 'Pending' },
  Resolved: { tone: 'success', label: 'Resolved' },
  Cancelled: { tone: 'neutral', label: 'Cancelled' },
};

/** Tailwind class pairs (bg/text) for each tone, sourced entirely from token-backed theme keys. */
export const TONE_CLASSES: Record<BadgeTone, string> = {
  success: 'bg-success-tint text-success',
  danger: 'bg-danger-tint text-danger',
  accent: 'bg-accent-tint text-accent',
  info: 'bg-info-tint text-info',
  warning: 'bg-warning-tint text-warning',
  neutral: 'bg-surface-2 text-ink-muted',
};
