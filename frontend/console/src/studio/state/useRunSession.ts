// File: useRunSession.ts
// Starts a run and follows it: one poll chain per run that stops the moment the run is terminal,
// when a different workflow is opened, or when the page unmounts - never a timer that outlives the
// thing it is watching. Poll cadence is nextPollDelayMs (quick, then backing off). A failed poll is
// tolerated (the run is still running server-side) up to MAX_CONSECUTIVE_POLL_FAILURES, shown to
// the author as a warning rather than silently freezing the view.

import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '../../api/errors';
import type { IRunsClient } from '../api/runsClient';
import { nextPollDelayMs, type RunTimelineDto } from '../domain/runs/runView';

const MAX_CONSECUTIVE_POLL_FAILURES = 5;

/** What the run panel and canvas render from. */
export interface RunSessionState {
  readonly phase: 'idle' | 'starting' | 'watching' | 'finished';
  readonly runId: string | null;
  readonly timeline: RunTimelineDto | null;
  /** Why starting failed (e.g. nothing promoted, quota), or null. */
  readonly startError: string | null;
  /** A transient or final problem reading the run's progress, or null. */
  readonly pollWarning: string | null;
  /** True while a cancel request is on its way to the Gateway. */
  readonly cancelling: boolean;
  /** Why the last cancel request was refused (already ended, not permitted, ...), or null. */
  readonly cancelError: string | null;
}

const IDLE: RunSessionState = { phase: 'idle', runId: null, timeline: null, startError: null, pollWarning: null, cancelling: false, cancelError: null };

/** Controls returned alongside the state. */
export interface RunSessionControls {
  /** Starts a run of the workflow's promoted version with this (already validated) JSON input. */
  readonly start: (inputPayloadJson: string) => Promise<void>;
  /**
   * Asks for the watched run to be cancelled, then re-reads it straight away so "Cancellation
   * requested" shows without waiting for the next poll. Cancellation is cooperative: the run keeps
   * going until its current step ends, so the session keeps polling until the run is final.
   */
  readonly cancel: () => Promise<void>;
  /** Forgets the current run and clears the canvas overlay. */
  readonly clear: () => void;
}

/** Follows runs of `workflowId`; switching workflows clears the session. */
export function useRunSession(client: IRunsClient, workflowId: string): readonly [RunSessionState, RunSessionControls] {
  const [state, setState] = useState<RunSessionState>(IDLE);
  // Bumped to invalidate any in-flight poll chain (new run, clear, workflow change, unmount).
  const generationRef = useRef(0);
  const abortRef = useRef<AbortController | null>(null);
  const timerRef = useRef<number | null>(null);
  // The run being watched and when it began (poll pacing), for cancel to resume the poll chain.
  const watchedRef = useRef<{ runId: string; startedAtMs: number } | null>(null);

  const stopPolling = useCallback(() => {
    generationRef.current += 1;
    abortRef.current?.abort();
    abortRef.current = null;
    if (timerRef.current !== null) {
      window.clearTimeout(timerRef.current);
      timerRef.current = null;
    }
  }, []);

  const poll = useCallback(
    (runId: string, generation: number, startedAtMs: number, failures: number) => {
      const controller = new AbortController();
      abortRef.current = controller;
      client
        .getTimeline(runId, controller.signal)
        .then((timeline) => {
          if (generation !== generationRef.current) return;
          setState((s) => ({ ...s, timeline, pollWarning: null, phase: timeline.isTerminal ? 'finished' : 'watching' }));
          if (!timeline.isTerminal) {
            timerRef.current = window.setTimeout(
              () => poll(runId, generation, startedAtMs, 0),
              nextPollDelayMs(Date.now() - startedAtMs),
            );
          }
        })
        .catch((err: unknown) => {
          if (generation !== generationRef.current || controller.signal.aborted) return;
          const final = (err instanceof ApiError && err.status === 404) || failures + 1 >= MAX_CONSECUTIVE_POLL_FAILURES;
          const message = err instanceof Error ? err.message : 'Could not read the run.';
          setState((s) => ({
            ...s,
            pollWarning: final ? `Stopped following this run: ${message}` : `Having trouble reading the run (${message}). Retrying…`,
            phase: final ? 'finished' : s.phase,
          }));
          if (!final) {
            timerRef.current = window.setTimeout(
              () => poll(runId, generation, startedAtMs, failures + 1),
              nextPollDelayMs(Date.now() - startedAtMs),
            );
          }
        });
    },
    [client],
  );

  const start = useCallback(
    async (inputPayloadJson: string) => {
      stopPolling();
      const generation = generationRef.current;
      setState({ ...IDLE, phase: 'starting' });
      try {
        const { runId } = await client.startRun(workflowId, inputPayloadJson);
        if (generation !== generationRef.current) return;
        setState({ ...IDLE, phase: 'watching', runId });
        watchedRef.current = { runId, startedAtMs: Date.now() };
        poll(runId, generation, watchedRef.current.startedAtMs, 0);
      } catch (err) {
        if (generation !== generationRef.current) return;
        setState({ ...IDLE, startError: err instanceof Error ? err.message : 'Could not start the run.' });
      }
    },
    [client, workflowId, poll, stopPolling],
  );

  const cancel = useCallback(async () => {
    const watched = watchedRef.current;
    if (!watched) return;
    setState((s) => ({ ...s, cancelling: true, cancelError: null }));
    try {
      await client.cancelRun(watched.runId);
      setState((s) => ({ ...s, cancelling: false }));
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Could not cancel the run.';
      setState((s) => ({ ...s, cancelling: false, cancelError: message }));
    }
    // Success or a 409 (it just ended): either way, read the run now and keep following it.
    if (watchedRef.current?.runId !== watched.runId) return;
    stopPolling();
    poll(watched.runId, generationRef.current, watched.startedAtMs, 0);
  }, [client, poll, stopPolling]);

  const clear = useCallback(() => {
    stopPolling();
    watchedRef.current = null;
    setState(IDLE);
  }, [stopPolling]);

  // A different workflow (or unmount) must not keep following the previous workflow's run.
  useEffect(() => {
    return () => {
      stopPolling();
    };
  }, [workflowId, stopPolling]);

  useEffect(() => {
    watchedRef.current = null;
    setState(IDLE);
  }, [workflowId]);

  return [state, { start, cancel, clear }] as const;
}
