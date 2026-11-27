/**
 * File: useQueryTest.ts
 * Added 2026-11-27 (build-project-connections-b, B4). One hook for a query test run in the editor: it posts the request (202), polls
 * the job until it is Completed, Failed or Expired, words the refusals, and holds the result (columns and at most 10 rows) in
 * component state ONLY. Nothing is written to the URL, local or session storage, a log or telemetry; `clear()` and unmounting drop
 * the result, and polling stops on a terminal state and on unmount.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { QueryTestInput, QueryTestResult } from '@/shared/api/IConnectionDataClient';
import { describeDataFailure } from './dataWords';

/** What the hook returns. */
export interface QueryTestState {
  /** The latest state of the test, or null before one ran. */
  result: QueryTestResult | null;
  /** The last refusal or read failure as one plain sentence, or null. */
  failure: string | null;
  /** True from the request until the test is finished. */
  running: boolean;
  /** Requests a test; the body is sent once and not kept. */
  start(body: QueryTestInput): Promise<void>;
  /** Drops the result and any failure (the editor calls this when a test value or the query changes, and on close). */
  clear(): void;
}

/** Whether a status is still open. */
function isOpen(status: string): boolean {
  return status === 'Pending' || status === 'Running';
}

/**
 * Runs and polls a query test.
 * @param connectionId The connection.
 * @param pollMs The poll interval in milliseconds (tests shorten it).
 * @returns The state and its actions.
 * @remarks
 * Steps:
 * 1. start posts the request; a refusal is worded and nothing runs.
 * 2. After a 202, poll `getQueryTest` every `pollMs` until the status is not Pending or Running; a failed poll is worded and polling stops.
 * 3. clear and unmount drop the result and stop polling (no state is set afterwards).
 */
export function useQueryTest(connectionId: string, pollMs = 1500): QueryTestState {
  const { connectionDataClient } = useClients();
  const [result, setResult] = useState<QueryTestResult | null>(null);
  const [jobId, setJobId] = useState<string | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [starting, setStarting] = useState(false);
  const alive = useRef(true);
  const generation = useRef(0);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const polling = jobId !== null && (result === null || isOpen(result.status));
  useEffect(() => {
    if (!polling || jobId === null) return undefined;
    const mine = generation.current;
    const handle = window.setTimeout(() => {
      connectionDataClient
        .getQueryTest(connectionId, jobId)
        .then((r) => {
          if (alive.current && generation.current === mine) setResult(r);
        })
        .catch((e: unknown) => {
          if (alive.current && generation.current === mine) {
            setFailure(describeDataFailure(e, 'read the test result'));
            setJobId(null);
            setResult(null);
          }
        });
    }, pollMs);
    return () => window.clearTimeout(handle);
  }, [polling, jobId, result, connectionId, connectionDataClient, pollMs]);

  const start = useCallback(
    async (body: QueryTestInput) => {
      generation.current += 1;
      const mine = generation.current;
      setFailure(null);
      setResult(null);
      setJobId(null);
      setStarting(true);
      try {
        const requested = await connectionDataClient.requestQueryTest(connectionId, body);
        if (alive.current && generation.current === mine) setJobId(requested.jobId);
      } catch (e) {
        if (alive.current && generation.current === mine) setFailure(describeDataFailure(e, 'run the test'));
      } finally {
        if (alive.current) setStarting(false);
      }
    },
    [connectionDataClient, connectionId],
  );

  const clear = useCallback(() => {
    generation.current += 1;
    setResult(null);
    setJobId(null);
    setFailure(null);
  }, []);

  return { result, failure, running: starting || polling, start, clear };
}
