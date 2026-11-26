/**
 * File: StepsGrid.tsx
 * The Steps tab body (build-run-readability): a filter bar (Outcome: All or Problems only; Kind; text search sent to the server as `q`),
 * the grid of steps in the server's order (newest first) with the columns Time, Step, Kind, Outcome, Result, Model and Duration, and the shared
 * pager. Rows expand in place (`StepRow`). The data, filters and live refresh come from `useRunStepsView`; which rows are expanded is held by
 * the page (so "Go to step" from the Issues list can open one) and survives refreshes. When a focus request arrives, the matching row
 * is scrolled into view.
 */
import { useEffect } from 'react';
import { Pager, pagingFrom } from '@/shared/ui';
import type { RunStepKind } from '@/shared/api/IRunStepsClient';
import { StepRow } from './StepRow';
import type { StepNames } from './stepFormat';
import type { RunStepsView } from './useRunStepsView';

/** The kinds a person can filter by. */
const KINDS: readonly RunStepKind[] = ['Agent', 'Tool', 'Rule', 'Decision', 'Transform', 'Approval', 'End', 'Other'];

/** A request to bring one row into view. */
export interface StepFocus {
  /** `nodeId#visit`. */
  key: string;
  /** Changes on every request so the same row can be asked for twice. */
  nonce: number;
}

/** Props of {@link StepsGrid}. */
export interface StepsGridProps {
  runId: string;
  view: RunStepsView;
  expanded: ReadonlySet<string>;
  onToggle(key: string): void;
  focus: StepFocus | null;
  /** Node id to display name, from the run's graph (absent: ids only). */
  names?: StepNames;
}

/**
 * The filter bar, grid and pager.
 * @param props See {@link StepsGridProps}.
 * @returns The tab body, with loading, error and empty states.
 * @remarks
 * Steps:
 * 1. Filters write to the view (the text is debounced there); changing one returns to page 1.
 * 2. Rows render in the order received; the pager is built from the server's total.
 * 3. A focus request scrolls the matching row into view once it is rendered.
 */
export function StepsGrid({ runId, view, expanded, onToggle, focus, names }: StepsGridProps) {
  const data = view.data;
  const filtered = view.query.outcome !== 'all' || view.query.kind !== '' || view.query.q !== '';

  useEffect(() => {
    if (!focus || !data) return;
    const row = Array.from(document.querySelectorAll<HTMLElement>('[data-step-key]')).find((el) => el.dataset.stepKey === focus.key);
    row?.scrollIntoView?.({ block: 'center' });
  }, [focus, data]);

  const paging = pagingFrom({
    page: view.query.page,
    pageSize: view.query.pageSize,
    totalCount: data?.totalCount ?? 0,
    setPage: view.setPage,
    setPageSize: view.setPageSize,
  });

  return (
    <div className="flex min-w-0 flex-col gap-3" data-testid="run-steps">
      <div className="flex flex-wrap items-end gap-3" role="search" aria-label="Filter steps">
        <div>
          <label className="field-label" htmlFor="steps-outcome">
            Outcome
          </label>
          <select id="steps-outcome" className="field-input" value={view.query.outcome} onChange={(e) => view.setOutcome(e.target.value as 'all' | 'problems')}>
            <option value="all">All</option>
            <option value="problems">Problems only</option>
          </select>
        </div>
        <div>
          <label className="field-label" htmlFor="steps-kind">
            Kind
          </label>
          <select id="steps-kind" className="field-input" value={view.query.kind} onChange={(e) => view.setKind(e.target.value as RunStepKind | '')}>
            <option value="">All kinds</option>
            {KINDS.map((k) => (
              <option key={k} value={k}>
                {k}
              </option>
            ))}
          </select>
        </div>
        <div className="min-w-48 flex-1">
          <label className="field-label" htmlFor="steps-search">
            Search
          </label>
          <input
            id="steps-search"
            type="search"
            className="field-input"
            maxLength={100}
            placeholder="Step name, result or error"
            value={view.searchText}
            onChange={(e) => view.setSearchText(e.target.value)}
          />
        </div>
      </div>

      {view.error ? (
        <p className="text-sm text-danger" role="alert">
          {view.error.status === 403 ? 'You do not have permission to view this run’s steps.' : view.error.message}
        </p>
      ) : !data ? (
        <p className="text-sm text-ink-soft">Loading steps…</p>
      ) : data.items.length === 0 ? (
        <div className="rounded-md border border-border bg-surface px-4 py-6 text-center text-sm text-ink-soft" data-testid="steps-empty">
          {filtered ? (
            <>
              No steps match these filters.{' '}
              <button type="button" className="text-accent hover:underline" onClick={view.clearFilters}>
                Clear filters
              </button>
            </>
          ) : data.isTerminal ? (
            'No steps were recorded for this run.'
          ) : (
            'No steps have been recorded yet.'
          )}
        </div>
      ) : (
        <div className="table-card">
          <table className="data-table min-w-[56rem] [&_td]:align-top" aria-label="Run steps">
            <thead>
              <tr>
                {['Time', 'Step', 'Kind', 'Outcome', 'Result', 'Model', 'Duration'].map((h) => (
                  <th key={h} scope="col">
                    {h}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {data.items.map((item) => (
                <StepRow key={`${item.nodeId}#${item.visit}`} item={item} issues={data.issues} runId={runId} expanded={expanded} onToggle={onToggle} names={names} />
              ))}
            </tbody>
          </table>
        </div>
      )}
      <Pager paging={paging} label="Steps pages" />
    </div>
  );
}
