/**
 * File: RunNodeSteps.tsx
 * Renders a run's per-node steps from Studio's shared timeline (`RunTimelineDto.nodes`), using the
 * same state vocabulary Studio's run panel uses (`toVisual` / `visualLabel` from runView.ts), so a
 * node reads the same in both places. Visual grammar follows `platform-flow-atlas.html` section 03:
 * a SOLID connector joins steps that have happened; a step still waiting on a person pulses in the
 * warning tone; a failed step shows its category and message. Nothing is invented: a step appears
 * only when the engine recorded it.
 */
import {
  formatDuration,
  latestStepByNode,
  stepDurationMs,
  toVisual,
  visualLabel,
  type NodeRunVisual,
  type RunNodeStepDto,
} from '../studio/domain/runs/runView';

/** Token classes for each step's dot -- tokens only, never literal colors. */
const DOT_CLASS: Record<NodeRunVisual, string> = {
  running: 'border-accent bg-accent-tint motion-safe:animate-pulse',
  succeeded: 'border-success bg-success-tint',
  failed: 'border-danger bg-danger-tint',
  'waiting-approval': 'border-warning bg-warning-tint motion-safe:animate-pulse',
  waiting: 'border-warning bg-warning-tint',
};

/** Props for {@link RunNodeSteps}. */
export interface RunNodeStepsProps {
  steps: readonly RunNodeStepDto[];
  /** "Now" in epoch ms, so a running step's elapsed time is computed against the caller's clock. */
  nowMs: number;
}

/**
 * The ordered list of node steps for one run.
 * @param props See {@link RunNodeStepsProps}.
 * @returns An ordered list, or null when there are no steps (the caller explains why).
 */
export function RunNodeSteps({ steps, nowMs }: RunNodeStepsProps) {
  if (steps.length === 0) return null;
  const latest = latestStepByNode(steps);
  return (
    <ol className="flex flex-col" aria-label="Node steps" data-testid="run-node-steps">
      {steps.map((step, i) => {
        const visual = toVisual(step.state);
        const duration = stepDurationMs(step, nowMs);
        const isLast = i === steps.length - 1;
        return (
          <li key={`${step.nodeId}-${step.visit}-${i}`} className="relative flex gap-3 pb-4 last:pb-0" data-testid={`run-step-${step.nodeId}`}>
            {!isLast && <span aria-hidden="true" className="absolute left-[7px] top-4 h-full w-0 border-l-2 border-solid border-accent" />}
            <span aria-hidden="true" className={`relative z-10 mt-1 h-4 w-4 flex-none rounded-full border-2 ${DOT_CLASS[visual]}`} />
            <div className="flex min-w-0 flex-col gap-0.5">
              <span className="flex flex-wrap items-center gap-2 text-sm text-ink">
                <span className="font-medium">{step.nodeId}</span>
                <span className="text-xs text-ink-muted">{step.nodeType}</span>
                {step.visit > 1 && <span className="text-xs text-ink-muted">visit {step.visit}</span>}
                {latest.get(step.nodeId) !== step && <span className="text-xs text-ink-muted">(earlier)</span>}
              </span>
              <span className={`text-xs ${visual === 'failed' ? 'text-danger' : 'text-ink-soft'}`}>
                {visualLabel(visual)}
                {duration !== null && ` · ${formatDuration(duration)}`}
                {step.errorCategory ? ` · ${step.errorCategory}` : ''}
              </span>
              {step.errorMessage && <span className="text-xs text-danger">{step.errorMessage}</span>}
              {!step.errorMessage && step.summary && <span className="text-xs text-ink-muted">{step.summary}</span>}
            </div>
          </li>
        );
      })}
    </ol>
  );
}
