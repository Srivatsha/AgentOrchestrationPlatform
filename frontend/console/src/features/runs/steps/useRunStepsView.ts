/**
 * File: useRunStepsView.ts
 * The state behind the Steps tab and the run header: the grid's filters (outcome, kind, text), paging, and the live read of
 * `useRunSteps`. The text box is debounced (300 ms) before it becomes the `q` sent to the server; any filter change returns to page 1.
 * It lives at the page level because the totals and the issues list above the tabs come from the same read.
 */
import { useEffect, useMemo, useState } from 'react';
import { DEFAULT_PAGE_SIZE } from '@/shared/ui';
import type { RunStepKind, RunStepsQuery } from '@/shared/api/IRunStepsClient';
import { useRunSteps, type UseRunStepsResult } from './useRunSteps';

/** How long the text box waits after the last key before it is sent. */
export const SEARCH_DEBOUNCE_MS = 300;

/** The filters and paging a view can change. */
export interface RunStepsView extends UseRunStepsResult {
  query: RunStepsQuery;
  /** What the text box shows right now (before the debounce). */
  searchText: string;
  setOutcome(outcome: 'all' | 'problems'): void;
  setKind(kind: RunStepKind | ''): void;
  setSearchText(text: string): void;
  setPage(page: number): void;
  setPageSize(size: number): void;
  /** Clears every filter and returns to page 1. */
  clearFilters(): void;
}

/**
 * Holds the filters and reads the steps.
 * @param runId The run.
 * @returns The data, the query, and the setters.
 * @remarks
 * Steps:
 * 1. Keep outcome, kind, page and size in state; keep the text box and a debounced copy of it.
 * 2. Changing outcome, kind or the debounced text resets the page to 1.
 * 3. Pass the query to `useRunSteps`, which polls while the run is going.
 */
export function useRunStepsView(runId: string | undefined): RunStepsView {
  const [outcome, setOutcomeState] = useState<'all' | 'problems'>('all');
  const [kind, setKindState] = useState<RunStepKind | ''>('');
  const [searchText, setSearchText] = useState('');
  const [q, setQ] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSizeState] = useState(DEFAULT_PAGE_SIZE);

  useEffect(() => {
    const id = window.setTimeout(() => {
      setQ((prev) => {
        const next = searchText.trim().slice(0, 100);
        if (next !== prev) setPage(1);
        return next;
      });
    }, SEARCH_DEBOUNCE_MS);
    return () => window.clearTimeout(id);
  }, [searchText]);

  const query = useMemo<RunStepsQuery>(() => ({ page, pageSize, outcome, kind, q }), [page, pageSize, outcome, kind, q]);
  const read = useRunSteps(runId, query);

  return {
    ...read,
    query,
    searchText,
    setOutcome: (value) => {
      setOutcomeState(value);
      setPage(1);
    },
    setKind: (value) => {
      setKindState(value);
      setPage(1);
    },
    setSearchText,
    setPage,
    setPageSize: (size) => {
      setPageSizeState(size);
      setPage(1);
    },
    clearFilters: () => {
      setOutcomeState('all');
      setKindState('');
      setSearchText('');
      setQ('');
      setPage(1);
    },
  };
}
