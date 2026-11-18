/**
 * File: useRunTimeline.ts
 * Follows one run's timeline for a read-only view (Console's run detail). It reads Studio's shared
 * timeline (`IRunTimelineReadClient`, the `RunTimelineDto` model) and owns only the polling:
 *
 * - it stops for good the moment the run is final (`isTerminal`), so a finished run costs nothing;
 * - it pauses while the browser tab is hidden and reads again as soon as the tab is visible;
 * - cadence is `nextPollDelayMs` (quick while young, backing off for long waits such as approvals);
 * - a failed read after the first success is tolerated (shown as a warning) up to a few attempts,
 *   while a 401/403/404 stops at once, because retrying will not change the answer.
 *
 * This is the only run follower in the Console: Studio no longer follows runs itself (its Test run
 * starts a run and navigates to /runs/:runId, where this hook drives the live timeline), so the hook
 * opens a run by id and has no start/cancel capability (ISP). Start, cancel and re-run live in
 * `IWorkflowRunControlClient` (studio/api/runsClient).
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { nextPollDelayMs, type RunTimelineDto } from '@/features/studio/domain/runs/runView';

/** Consecutive failed reads tolerated before the hook stops following the run. */
const MAX_CONSECUTIVE_FAILURES = 5;

/** What `useRunTimeline` exposes to a view. */
export interface UseRunTimelineResult {
  timeline: RunTimelineDto | null;
  /** True until the first read finishes (success or failure). */
  isLoading: boolean;
  /** Set when the run could not be read at all, or following it was given up. */
  error: ApiError | null;
  /** A transient read problem while still following, or null. */
  warning: string | null;
  /** True while polling is paused because the tab is hidden. */
  paused: boolean;
  /** Reads the timeline now (e.g. right after Cancel) and resumes following if it was stopped by a warning. */
  refresh(): void;
}

/**
 * Follows `runId`'s timeline until the run is final.
 * @param runId The run to follow, or null/undefined to do nothing.
 * @returns The latest timeline plus loading, error, warning, paused, and a `refresh` trigger.
 * @remarks
 * Steps:
 * 1. On a new `runId`, reset and read the timeline once.
 * 2. After each read, if the run is final, stop: no timer is scheduled.
 * 3. Otherwise schedule the next read after `nextPollDelayMs(time since first read)`.
 * 4. When the tab becomes hidden, clear the timer and abort the in-flight read; when it becomes
 *    visible again, read immediately and resume.
 * 5. On unmount or a new `runId`, abort everything (a late reply never updates a stale view).
 */
export function useRunTimeline(runId: string | null | undefined): UseRunTimelineResult {
  const { runTimelineClient } = useClients();
  const [timeline, setTimeline] = useState<RunTimelineDto | null>(null);
  const [isLoading, setIsLoading] = useState(Boolean(runId));
  const [error, setError] = useState<ApiError | null>(null);
  const [warning, setWarning] = useState<string | null>(null);
  const [paused, setPaused] = useState(false);
  const [refreshToken, setRefreshToken] = useState(0);
  // Bumped by `refresh` so the effect below restarts its chain straight away.
  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);
  const finalRef = useRef(false);

  useEffect(() => {
    if (!runId) {
      setTimeline(null);
      setIsLoading(false);
      return;
    }
    let cancelled = false;
    let timer: number | null = null;
    let controller: AbortController | null = null;
    let failures = 0;
    const firstReadAt = Date.now();
    finalRef.current = false;
    setError(null);
    setWarning(null);
    if (refreshToken === 0) {
      setTimeline(null);
      setIsLoading(true);
    }

    /** Clears the pending timer and aborts the in-flight read. */
    function halt(): void {
      if (timer !== null) window.clearTimeout(timer);
      timer = null;
      controller?.abort();
      controller = null;
    }

    /** Reads once, then schedules the next read unless the run is final or the tab is hidden. */
    function read(): void {
      if (cancelled || finalRef.current) return;
      controller = new AbortController();
      const mine = controller;
      runTimelineClient
        .getTimeline(runId as string, mine.signal)
        .then((next) => {
          if (cancelled || mine.signal.aborted) return;
          failures = 0;
          setTimeline(next);
          setWarning(null);
          setError(null);
          setIsLoading(false);
          if (next.isTerminal) {
            finalRef.current = true;
            return;
          }
          schedule();
        })
        .catch((err: unknown) => {
          if (cancelled || mine.signal.aborted) return;
          const apiError = err instanceof ApiError ? err : new ApiError('Failed to read the run.', null, 'unknown');
          failures += 1;
          const hopeless = apiError.status === 401 || apiError.status === 403 || apiError.status === 404;
          setIsLoading(false);
          if (hopeless || failures >= MAX_CONSECUTIVE_FAILURES) {
            finalRef.current = true;
            setError(apiError);
            return;
          }
          setWarning(`Having trouble reading the run (${apiError.message}). Retrying...`);
          schedule();
        });
    }

    /** Queues the next read, unless the tab is hidden (the visibility handler resumes it). */
    function schedule(): void {
      if (document.hidden) {
        setPaused(true);
        return;
      }
      timer = window.setTimeout(read, nextPollDelayMs(Date.now() - firstReadAt));
    }

    /** Pauses while hidden; reads at once when visible again (unless the run already ended). */
    function onVisibility(): void {
      if (finalRef.current) return;
      if (document.hidden) {
        halt();
        setPaused(true);
      } else {
        setPaused(false);
        halt();
        read();
      }
    }

    document.addEventListener('visibilitychange', onVisibility);
    if (document.hidden) {
      setPaused(true);
      // A tab opened in the background still needs one read so the page has something to show.
      read();
    } else {
      setPaused(false);
      read();
    }

    return () => {
      cancelled = true;
      halt();
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [runTimelineClient, runId, refreshToken]);

  return { timeline, isLoading, error, warning, paused, refresh };
}
