/**
 * File: RunIssues.tsx
 * The two things under the run header that read the same Steps read: the totals card (steps, agent steps, model calls, cost,
 * duration; a run with no agents shows 0 and $0.00) and the Issues card, one issue per row: a severity chip (Error red, Warning
 * amber, Note neutral), the plain message, a count when more than one, and the action on the right. Go to step opens the Steps
 * tab on that row, How to fix shows the fix text inline, Show full opens the full payload. The card is hidden when there are no issues.
 * Revision 1: both cards have a themed header band; the Issues card collapses (remembered per signed-in user in localStorage; a
 * storage failure is ignored), and a grouped issue (count above one) expands to its occurrences, one line each with its own Go to step.
 */
import { useContext, useState } from 'react';
import { Button } from '@/shared/ui';
import { IconChevronDown, IconChevronRight } from '@/shared/ui/icons';
import { AuthContext } from '@/features/auth/AuthContext';
import type { RunIssueDto, RunStepsTotalsDto } from '@/shared/api/IRunStepsClient';
import { formatDuration } from '@/features/studio/domain/runs/runView';
import { PayloadDialog } from './PayloadView';
import { StepChip } from './StepChip';
import { formatUsd, stepTitle, type ChipTone, type StepNames } from './stepFormat';

/** Chip tone per severity. */
const SEVERITY_TONE: Readonly<Record<RunIssueDto['severity'], ChipTone>> = { Error: 'danger', Warning: 'warning', Note: 'neutral' };

/** Prefix of the localStorage key that remembers the collapsed Issues card. */
export const ISSUES_COLLAPSED_KEY = 'run-issues-collapsed';

/**
 * Reads the remembered collapsed state.
 * @param key The storage key.
 * @returns True when stored as collapsed; false when absent or when storage throws.
 */
function readCollapsed(key: string): boolean {
  try {
    return window.localStorage.getItem(key) === '1';
  } catch {
    return false;
  }
}

/**
 * Remembers the collapsed state; a storage failure is swallowed.
 * @param key The storage key.
 * @param collapsed The state to keep.
 */
function writeCollapsed(key: string, collapsed: boolean): void {
  try {
    window.localStorage.setItem(key, collapsed ? '1' : '0');
  } catch {
    /* private mode or full storage: the choice just is not remembered */
  }
}

/**
 * The header totals of a run.
 * @param props The totals.
 * @returns A card with a header band and a definition list of the five numbers.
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
    <section className="overflow-hidden rounded-md border border-border bg-surface" aria-label="Run totals" data-testid="run-totals">
      <h2 className="band-header m-0">Totals</h2>
      <dl className="m-0 flex flex-wrap gap-x-6 gap-y-1 px-4 py-2">
        {items.map(([label, value]) => (
          <div key={label} className="flex flex-col">
            <dt className="text-xs uppercase tracking-wide text-ink-soft">{label}</dt>
            <dd className="m-0 text-sm font-semibold text-ink" data-testid={`run-total-${label.toLowerCase().replace(/ /g, '-')}`}>
              {value}
            </dd>
          </div>
        ))}
      </dl>
    </section>
  );
}

/** Props of {@link RunIssuesList}. */
export interface RunIssuesListProps {
  runId: string;
  issues: readonly RunIssueDto[];
  /** Go to step: the page switches to the Steps tab and opens the row. */
  onGoToStep(issue: RunIssueDto): void;
  /** Node id to display name, for the occurrence lines. */
  names?: StepNames;
}

/**
 * The issues of a run.
 * @param props See {@link RunIssuesListProps}.
 * @returns The card, or nothing when there are no issues.
 * @remarks
 * Steps:
 * 1. The header band holds a chevron button "Issues (N)" with `aria-expanded`; the collapsed state is read from and written to
 *    localStorage under a key that includes the signed-in user id when there is one (all storage calls are guarded).
 * 2. One row per issue: severity chip, message, "x N" when the count is above one, and the action button.
 * 3. A grouped issue has a "Show occurrences" toggle listing each place (step name, visit above one, "call #n") with its own Go to step.
 * 4. How to fix toggles the fix text under the row; Show full opens a dialog with the full payload; Go to step calls the page.
 */
export function RunIssuesList({ runId, issues, onGoToStep, names }: RunIssuesListProps) {
  const userId = useContext(AuthContext)?.session?.userId;
  const storageKey = userId ? `${ISSUES_COLLAPSED_KEY}:${userId}` : ISSUES_COLLAPSED_KEY;
  const [collapsed, setCollapsed] = useState<boolean>(() => readCollapsed(storageKey));
  const [openFix, setOpenFix] = useState<ReadonlySet<number>>(new Set());
  const [openOcc, setOpenOcc] = useState<ReadonlySet<number>>(new Set());
  const [full, setFull] = useState<RunIssueDto | null>(null);
  if (issues.length === 0) return null;

  /** Flips the whole card and remembers the choice. */
  function toggleCard(): void {
    const next = !collapsed;
    setCollapsed(next);
    writeCollapsed(storageKey, next);
  }

  /** Flips an index in a set state. */
  function flip(setter: (f: (prev: ReadonlySet<number>) => ReadonlySet<number>) => void, i: number): void {
    setter((prev) => {
      const next = new Set(prev);
      if (next.has(i)) next.delete(i);
      else next.add(i);
      return next;
    });
  }

  return (
    <section aria-label="Issues" className="overflow-hidden rounded-md border border-border bg-surface" data-testid="run-issues">
      <h2 className="band-header m-0">
        <button
          type="button"
          aria-expanded={!collapsed}
          aria-controls="run-issues-body"
          onClick={toggleCard}
          data-testid="run-issues-toggle"
          className="flex items-center gap-1 rounded-sm font-semibold uppercase tracking-wide focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
        >
          {collapsed ? <IconChevronRight size={14} aria-hidden /> : <IconChevronDown size={14} aria-hidden />}
          Issues ({issues.length})
        </button>
      </h2>
      {!collapsed && (
        <ul id="run-issues-body" className="m-0 list-none divide-y divide-border p-0">
          {issues.map((issue, i) => {
            const hasFix = Boolean(issue.fix);
            const action = issue.action === 'howToFix' && !hasFix ? 'goToStep' : issue.action;
            const occurrences = issue.occurrences ?? [];
            const grouped = issue.count > 1 && occurrences.length > 0;
            return (
              <li key={`${issue.code}-${issue.nodeId}-${issue.visit}-${issue.toolCallIndex ?? 'x'}-${i}`} className="flex flex-col gap-1 px-4 py-2" data-testid="run-issue">
                <div className="flex flex-wrap items-center gap-3">
                  <StepChip label={issue.severity} tone={SEVERITY_TONE[issue.severity]} />
                  <span className="min-w-0 flex-1 text-sm text-ink">{issue.message}</span>
                  {issue.count > 1 && <span className="text-xs text-ink-soft" aria-label={`${issue.count} occurrences`}>×{issue.count}</span>}
                  {grouped && (
                    <Button size="sm" variant="ghost" aria-expanded={openOcc.has(i)} onClick={() => flip(setOpenOcc, i)}>
                      {openOcc.has(i) ? 'Hide occurrences' : 'Show occurrences'}
                    </Button>
                  )}
                  {action === 'goToStep' && (
                    <Button size="sm" variant="secondary" onClick={() => onGoToStep(issue)}>
                      Go to step
                    </Button>
                  )}
                  {action === 'howToFix' && (
                    <Button size="sm" variant="secondary" aria-expanded={openFix.has(i)} onClick={() => flip(setOpenFix, i)}>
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
                {grouped && openOcc.has(i) && (
                  <ul className="m-0 flex list-none flex-col gap-1 rounded-sm bg-surface-2 p-2" aria-label="Occurrences" data-testid="run-issue-occurrences">
                    {occurrences.map((o, k) => {
                      const title = stepTitle(o.nodeId, names);
                      return (
                        <li key={`${o.nodeId}-${o.visit}-${o.toolCallIndex ?? 'x'}-${k}`} className="flex flex-wrap items-center gap-2 text-sm text-ink" data-testid="run-issue-occurrence">
                          <span className="min-w-0 max-w-[24rem] truncate whitespace-nowrap" title={title.text}>
                            {title.text}
                          </span>
                          {o.visit > 1 && <span className="text-xs text-ink-soft">visit {o.visit}</span>}
                          {o.toolCallIndex !== null && o.toolCallIndex !== undefined && <span className="text-xs text-ink-soft">call #{o.toolCallIndex + 1}</span>}
                          <Button size="sm" variant="ghost" onClick={() => onGoToStep({ ...issue, nodeId: o.nodeId, visit: o.visit, toolCallIndex: o.toolCallIndex })}>
                            Go to step
                          </Button>
                        </li>
                      );
                    })}
                    {issue.count > occurrences.length && (
                      <li className="text-xs text-ink-soft">
                        Showing the newest {occurrences.length} of {issue.count}.
                      </li>
                    )}
                  </ul>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {full && <PayloadDialog runId={runId} nodeId={full.nodeId} visit={full.visit} toolCallIndex={full.toolCallIndex} onClose={() => setFull(null)} />}
    </section>
  );
}
