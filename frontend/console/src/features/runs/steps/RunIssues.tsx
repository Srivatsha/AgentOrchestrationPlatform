/**
 * File: RunIssues.tsx
 * The two things under the run header that read the same Steps read: the totals strip (steps, agent steps, model calls, cost,
 * duration; a run with no agents shows 0 and $0.00) and the Issues list, one issue per row: a severity chip (Error red, Warning
 * amber, Note neutral), the plain message, a count when more than one, and the action on the right. Go to step opens the Steps
 * tab on that row, How to fix shows the fix text inline, Show full opens the full payload. The list is hidden when there are no issues.
 */
import { useState } from 'react';
import { Button } from '@/shared/ui';
import type { RunIssueDto, RunStepsTotalsDto } from '@/shared/api/IRunStepsClient';
import { formatDuration } from '@/features/studio/domain/runs/runView';
import { PayloadDialog } from './PayloadView';
import { StepChip } from './StepChip';
import { formatUsd, type ChipTone } from './stepFormat';

/** Chip tone per severity. */
const SEVERITY_TONE: Readonly<Record<RunIssueDto['severity'], ChipTone>> = { Error: 'danger', Warning: 'warning', Note: 'neutral' };

/**
 * The header totals of a run.
 * @param props The totals.
 * @returns A definition list of the five numbers.
 */
export function RunTotalsStrip({ totals }: { totals: RunStepsTotalsDto }) {
  const items: Array<[string, string]> = [
    ['Steps', String(totals.steps)],
    ['Agent steps', String(totals.agentSteps)],
    ['Model calls', String(totals.modelCalls)],
    ['Cost', formatUsd(totals.costUsd)],
    ['Duration', formatDuration(totals.durationMs)],
  ];
  return (
    <dl className="flex flex-wrap gap-x-6 gap-y-1 rounded-md border border-border bg-surface px-4 py-2" aria-label="Run totals" data-testid="run-totals">
      {items.map(([label, value]) => (
        <div key={label} className="flex flex-col">
          <dt className="text-xs uppercase tracking-wide text-ink-soft">{label}</dt>
          <dd className="m-0 text-sm font-semibold text-ink" data-testid={`run-total-${label.toLowerCase().replace(/ /g, '-')}`}>
            {value}
          </dd>
        </div>
      ))}
    </dl>
  );
}

/** Props of {@link RunIssuesList}. */
export interface RunIssuesListProps {
  runId: string;
  issues: readonly RunIssueDto[];
  /** Go to step: the page switches to the Steps tab and opens the row. */
  onGoToStep(issue: RunIssueDto): void;
}

/**
 * The issues of a run.
 * @param props See {@link RunIssuesListProps}.
 * @returns The list, or nothing when there are no issues.
 * @remarks
 * Steps:
 * 1. One row per issue: severity chip, message, "x N" when the count is above one, and the action button.
 * 2. How to fix toggles the fix text under the row; Show full opens a dialog with the full payload; Go to step calls the page.
 */
export function RunIssuesList({ runId, issues, onGoToStep }: RunIssuesListProps) {
  const [openFix, setOpenFix] = useState<ReadonlySet<number>>(new Set());
  const [full, setFull] = useState<RunIssueDto | null>(null);
  if (issues.length === 0) return null;

  /** Flips the fix text of one issue. */
  function toggleFix(i: number): void {
    setOpenFix((prev) => {
      const next = new Set(prev);
      if (next.has(i)) next.delete(i);
      else next.add(i);
      return next;
    });
  }

  return (
    <section aria-label="Issues" className="rounded-md border border-border bg-surface" data-testid="run-issues">
      <h2 className="border-b border-border px-4 py-2 text-sm font-medium uppercase tracking-wide text-ink-soft">Issues ({issues.length})</h2>
      <ul className="m-0 list-none divide-y divide-border p-0">
        {issues.map((issue, i) => {
          const hasFix = Boolean(issue.fix);
          const action = issue.action === 'howToFix' && !hasFix ? 'goToStep' : issue.action;
          return (
            <li key={`${issue.code}-${issue.nodeId}-${issue.visit}-${issue.toolCallIndex ?? 'x'}-${i}`} className="flex flex-col gap-1 px-4 py-2" data-testid="run-issue">
              <div className="flex flex-wrap items-center gap-3">
                <StepChip label={issue.severity} tone={SEVERITY_TONE[issue.severity]} />
                <span className="min-w-0 flex-1 text-sm text-ink">{issue.message}</span>
                {issue.count > 1 && <span className="text-xs text-ink-soft" aria-label={`${issue.count} occurrences`}>×{issue.count}</span>}
                {action === 'goToStep' && (
                  <Button size="sm" variant="secondary" onClick={() => onGoToStep(issue)}>
                    Go to step
                  </Button>
                )}
                {action === 'howToFix' && (
                  <Button size="sm" variant="secondary" aria-expanded={openFix.has(i)} onClick={() => toggleFix(i)}>
                    How to fix
                  </Button>
                )}
                {action === 'showFull' && (
                  <Button size="sm" variant="secondary" onClick={() => setFull(issue)}>
                    Show full
                  </Button>
                )}
              </div>
              {action === 'howToFix' && openFix.has(i) && issue.fix && (
                <p className="m-0 rounded-sm bg-surface-2 px-3 py-2 text-sm text-ink" data-testid="run-issue-fix">
                  {issue.fix}
                </p>
              )}
            </li>
          );
        })}
      </ul>
      {full && <PayloadDialog runId={runId} nodeId={full.nodeId} visit={full.visit} toolCallIndex={full.toolCallIndex} onClose={() => setFull(null)} />}
    </section>
  );
}
