/**
 * File: RunTimeline.tsx
 * Renders a run's execution timeline using the exact visual grammar
 * `platform-flow-atlas.html`'s "Run lifecycle" diagram already established, so a stakeholder who
 * reviewed that diagram recognizes this view immediately rather than learning a second visual
 * language for the same state machine: pill-shaped steps for in-flight states (Queued,
 * Dispatched, Running, Retrying), a thicker-bordered rectangle for terminal states (Completed,
 * Failed, Cancelled), an accent-tinted pill for the Paused/awaiting-approval state, a SOLID
 * connector between two steps that have both already happened, and a DASHED connector leading to
 * a step that hasn't happened yet (mirroring the atlas's own solid-vs-dashed distinction, not a
 * new one invented here).
 */
import { RunStatusBadge } from './StatusBadge';
import type { RunTimelineEntry } from '../api/types';

/** Renders one run's full timeline as a vertical sequence of steps. */
export function RunTimeline({ entries }: { entries: RunTimelineEntry[] }) {
  return (
    <ol className="relative flex flex-col gap-0" aria-label="Run execution timeline">
      {entries.map((entry, i) => {
        const isLast = i === entries.length - 1;
        const nextIsPending = !isLast && entries[i + 1].phase === 'pending';
        return (
          <li key={entry.id} className="relative flex gap-3 pb-6 last:pb-0">
            {!isLast && (
              <span
                aria-hidden="true"
                className={`absolute left-[7px] top-4 h-full w-0 border-l-2 ${
                  nextIsPending ? 'border-dashed border-ink-muted' : 'border-solid border-accent'
                }`}
              />
            )}
            <span
              aria-hidden="true"
              className={`relative z-10 mt-1 h-4 w-4 flex-none rounded-full border-2 ${
                entry.phase === 'pending'
                  ? 'border-ink-muted bg-surface'
                  : entry.phase === 'current'
                    ? 'border-accent bg-accent-tint motion-safe:animate-pulse'
                    : 'border-success bg-success-tint'
              }`}
            />
            <div className="flex flex-col gap-1">
              <div className="flex items-center gap-2">
                <span className="font-medium text-sm text-ink">{entry.label}</span>
                <RunStatusBadge status={entry.status} />
              </div>
              {entry.timestamp && (
                <time dateTime={entry.timestamp.toISOString()} className="text-xs text-ink-soft">
                  {entry.timestamp.toLocaleString()}
                </time>
              )}
            </div>
          </li>
        );
      })}
    </ol>
  );
}
