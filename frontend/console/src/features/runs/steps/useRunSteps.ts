/**
 * File: useRunSteps.ts
 * Reads one run's steps (`GET /api/v1/runs/{id}/steps`: header totals, issues and one page of steps) for the run page and
 * keeps it fresh while the run is going. It follows the pattern of `useRunTimeline`:
 * - it reads again every 3 seconds while the answer says the run is not terminal, and stops for good once `isTerminal` is true;
 * - it pauses while the browser tab is hidden and reads at once when the tab is visible again;
 * - a refresh keeps the last answer on screen (no flash), a change of filters or page reads at once and also keeps the last answer until the new one lands;
 * - a 401/403/404 stops following, because retrying will not change the answer; other failed refreshes are tried again.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunStepsPageDto, RunStepsQuery } from '@/shared/api/IRunStepsClient';

/** Time between reads while the run is going. */
export const RUN_STEPS_POLL_MS = 3000;

/** What the hook gives a view. */
export interface UseRunStepsResult {
  /** The latest answer, or null before the first one. */
  data: RunStepsPageDto | null;
  /** True until the first read finishes. */
  isLoading: boolean;
  /** Set when the steps could not be read. */
  error: ApiError | null;
  /** Reads now. */
  refresh(): void;
}

/**
 * Follows a run's steps.
 * @param runId The run, or undefined to do nothing.
 * @param query Page, size and filters (pass a debounced `q`).
 * @returns The latest answer plus loading, error and a refresh trigger.
 * @remarks
 * Steps:
 * 1. On a new run, query or refresh, clear the timer and read once (the previous answer stays shown).
 * 2. After a read, if the run is terminal stop; otherwise schedule the next read after `RUN_STEPS_POLL_MS`.
 * 3. While the tab is hidden do not schedule; when it is visible again read at once.
 * 4. On unmount or a new query abort the read so a late answer never lands on another view.
 */
export function useRunSteps(runId: string | undefined, query: RunStepsQuery): UseRunStepsResult {
  const { runStepsClient } = useClients();
  const [data, setData] = useState<RunStepsPageDto | null>(null);
  const [isLoading, setIsLoading] = useState(Boolean(runId));
  const [error, setError] = useState<ApiError | null>(null);
  const [token, setToken] = useState(0);
  const refresh = useCallback(() => setToken((t) => t + 1), []);
  const { page, pageSize, outcome, kind, q } = query;

  useEffect(() => {
    if (!runId) return;
    let cancelled = false;
    let stopped = false;
    let timer: number | null = null;
    let controller: AbortController | null = null;

    /** Clears the timer and aborts the read in flight. */
    function halt(): void {
      if (timer !== null) window.clearTimeout(timer);
      timer = null;
      controller?.abort();
      controller = null;
    }

    /** Reads once, then schedules the next read unless the run is terminal. */
    function read(): void {
      if (cancelled || stopped) return;
      controller = new AbortController();
      const mine = controller;
      runStepsClient
        .getSteps(runId as string, { page, pageSize, outcome, kind, q }, mine.signal)
        .then((next) => {
          if (cancelled || mine.signal.aborted) return;
          setData(next);
          setError(null);
          setIsLoading(false);
          if (next.isTerminal) stopped = true;
          else schedule();
        })
        .catch((err: unknown) => {
          if (cancelled || mine.signal.aborted) return;
          const apiError = err instanceof ApiError ? err : new ApiError('Failed to read the steps.', null, 'unknown');
          setIsLoading(false);
          if (apiError.status === 401 || apiError.status === 403 || apiError.status === 404 || apiError.status === 400) {
            stopped = true;
            setError(apiError);
            return;
          }
          // A failed refresh keeps the last answer; the first failure is shown.
          setData((prev) => {
            if (prev === null) setError(apiError);
            return prev;
          });
          schedule();
        });
    }

    /** Queues the next read, unless the tab is hidden (the visibility handler resumes it). */
    function schedule(): void {
      if (document.hidden) return;
      timer = window.setTimeout(read, RUN_STEPS_POLL_MS);
    }

    /** Pauses while hidden, reads at once when visible again. */
    function onVisibility(): void {
      if (stopped || cancelled) return;
      halt();
      if (!document.hidden) read();
    }

    document.addEventListener('visibilitychange', onVisibility);
    read();
    return () => {
      cancelled = true;
      halt();
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [runStepsClient, runId, page, pageSize, outcome, kind, q, token]);

  return { data, isLoading, error, refresh };
}
