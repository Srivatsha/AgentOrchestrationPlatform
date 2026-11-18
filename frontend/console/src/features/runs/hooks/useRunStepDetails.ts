/**
 * File: useRunStepDetails.ts
 * Reads one run step's own details (input, output, attempts, LLM usage) for the step details drawer.
 * It reads once when a step is opened, never on the run timeline's polls: the effect depends only on the
 * run, node and visit. While the step itself is still live (Running, Waiting, WaitingOnApproval) it reads
 * again on a modest interval, quietly (the last good answer stays on screen); it stops the moment the
 * step has finished, when another step is opened, or when the drawer closes. A failure on the very first
 * read is an error state; a failed refresh keeps the last answer. 401/403/404 never retry.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunStepDetailsDto, StepDetailState } from '@/shared/api/IRunStepDetailsClient';

/** How long a live step waits before it is read again. */
export const STEP_DETAILS_REFRESH_MS = 5000;

/** What the drawer renders. */
export type StepDetailsState =
  | { status: 'idle' }
  | { status: 'loading' }
  | { status: 'error'; error: ApiError }
  | { status: 'ready'; details: RunStepDetailsDto };

/**
 * True while the step can still change.
 * @param state The step's state.
 * @returns Whether it is Running, Waiting or WaitingOnApproval.
 */
export function isLiveStepState(state: StepDetailState): boolean {
  return state === 'Running' || state === 'Waiting' || state === 'WaitingOnApproval';
}

/**
 * Loads (and, while live, refreshes) one step's details.
 * @param runId The run.
 * @param nodeId The step's node, or null when nothing readable is selected (no step recorded).
 * @param visit The visit number from the timeline.
 * @returns The state, plus `retry` to read again after an error.
 * @remarks
 * Steps:
 * 1. With no node, do nothing (idle). Otherwise show loading and read.
 * 2. On success, show the details; if the step is live, schedule one more read after the interval.
 * 3. A later read replaces the details without flashing loading; a failed later read is ignored and tried again.
 * 4. A failed first read is an error; 401/403/404 stop for good.
 * 5. The interval pauses while the tab is hidden (document.hidden) and reads once when it is visible again.
 * 6. On a new step, retry, or unmount: cancel the timer and abort the request, so a late reply cannot land on another step.
 */
export function useRunStepDetails(runId: string, nodeId: string | null, visit: number): StepDetailsState & { retry: () => void } {
  const { runStepDetailsClient } = useClients();
  const [state, setState] = useState<StepDetailsState>({ status: nodeId ? 'loading' : 'idle' });
  const [attempt, setAttempt] = useState(0);
  const retry = useCallback(() => setAttempt((n) => n + 1), []);

  useEffect(() => {
    if (!nodeId) {
      setState({ status: 'idle' });
      return;
    }
    let cancelled = false;
    let timer: number | null = null;
    let controller: AbortController | null = null;
    let due = false;
    setState({ status: 'loading' });

    /** Queues the next quiet read; while the tab is hidden it only notes that one is due (the visibility handler reads it). */
    function schedule(): void {
      if (document.hidden) {
        due = true;
        return;
      }
      timer = window.setTimeout(() => read(false), STEP_DETAILS_REFRESH_MS);
    }

    /** Hiding the tab cancels a queued read (remembering it is due); showing it again reads once at once. */
    function onVisibility(): void {
      if (cancelled) return;
      if (document.hidden) {
        if (timer !== null) {
          window.clearTimeout(timer);
          timer = null;
          due = true;
        }
        return;
      }
      if (!due) return;
      due = false;
      read(false);
    }

    /** Reads once; `first` says whether a failure is an error state or a quietly skipped refresh. */
    function read(first: boolean): void {
      controller = new AbortController();
      const mine = controller;
      runStepDetailsClient
        .getStepDetails(runId, nodeId as string, visit, mine.signal)
        .then((details) => {
          if (cancelled || mine.signal.aborted) return;
          setState({ status: 'ready', details });
          if (isLiveStepState(details.state)) schedule();
        })
        .catch((err: unknown) => {
          if (cancelled || mine.signal.aborted) return;
          const error = err instanceof ApiError ? err : new ApiError('Could not read the step details.', null, 'unknown');
          const hopeless = error.status === 401 || error.status === 403 || error.status === 404;
          if (first || hopeless) {
            setState({ status: 'error', error });
            return;
          }
          schedule();
        });
    }

    document.addEventListener('visibilitychange', onVisibility);
    read(true);
    return () => {
      cancelled = true;
      document.removeEventListener('visibilitychange', onVisibility);
      if (timer !== null) window.clearTimeout(timer);
      controller?.abort();
    };
  }, [runStepDetailsClient, runId, nodeId, visit, attempt]);

  return { ...state, retry };
}
