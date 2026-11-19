/**
 * File: useTestJob.ts
 * Added 2026-11-19 (build-connection-wizard). One hook for every wizard step that asks the Runner to test a Draft
 * revision (the Test step's reachability or test request, and Discover's sample request): it posts the request (202),
 * polls the test until it is Completed or Expired, and words the refusals (an open test, the rate limit). Polling stops
 * on a terminal state and when the component unmounts. A test is a short job in the execution zone, never a call from
 * this page.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { WizardTestRequest } from '@/shared/api/IConnectionWizardClient';
import type { ConnectionTest } from '@/shared/api/IConnectorFrameworkClient';
import { describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';
import { isTerminal } from '../connectionTestMessages';

/** The sentence for a 429 TEST_RATE_LIMITED. */
export const RATE_LIMIT_MESSAGE =
  'Too many tests just now. The limits are 10 per 10 minutes for you and 20 per hour for this connection. Wait a while and try again.';

/** What the hook returns. */
export interface TestJob {
  /** The latest state of the test, or null before one was requested. */
  test: ConnectionTest | null;
  /** The last refusal or read failure, or null. */
  failure: FrameworkFailure | null;
  /** True from the request until the test is finished. */
  running: boolean;
  /** Requests a test of the given connection. */
  start(connectionId: string, body: WizardTestRequest): Promise<void>;
  /** Forgets the last test and failure. */
  reset(): void;
}

/**
 * Runs and polls tests.
 * @param pollMs The poll interval in milliseconds (tests shorten it).
 * @returns The job state and its two actions.
 * @remarks
 * Steps:
 * 1. start posts the request; a 429 or 409 is worded and nothing runs.
 * 2. After a 202, poll `getTest` every `pollMs` until the status is Completed or Expired; a failed poll is shown and polling stops.
 * 3. Unmounting stops the polling (no state is set afterwards).
 */
export function useTestJob(pollMs = 1500): TestJob {
  const { connectionWizardClient } = useClients();
  const [test, setTest] = useState<ConnectionTest | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [starting, setStarting] = useState(false);
  const [connectionId, setConnectionId] = useState<string | null>(null);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const openTestId = test && !isTerminal(test) ? test.testId : null;
  useEffect(() => {
    if (!openTestId || !connectionId) return undefined;
    const handle = window.setTimeout(() => {
      connectionWizardClient
        .getTest(connectionId, openTestId)
        .then((t) => {
          if (alive.current) setTest(t);
        })
        .catch((e: unknown) => {
          if (alive.current) {
            setFailure(describeFrameworkFailure(e, 'read the test result'));
            setTest(null);
          }
        });
    }, pollMs);
    return () => window.clearTimeout(handle);
  }, [openTestId, test, connectionId, connectionWizardClient, pollMs]);

  const start = useCallback(
    async (id: string, body: WizardTestRequest) => {
      setFailure(null);
      setTest(null);
      setStarting(true);
      setConnectionId(id);
      try {
        const requested = await connectionWizardClient.requestTest(id, body);
        if (alive.current) setTest(requested);
      } catch (e) {
        if (!alive.current) return;
        if (e instanceof ApiError && (e.code === 'TEST_RATE_LIMITED' || e.status === 429)) {
          setFailure({ kind: 'unknown', message: RATE_LIMIT_MESSAGE, reload: false, problems: [] });
        } else {
          setFailure(describeFrameworkFailure(e, 'request a test'));
        }
      } finally {
        if (alive.current) setStarting(false);
      }
    },
    [connectionWizardClient],
  );

  const reset = useCallback(() => {
    setTest(null);
    setFailure(null);
  }, []);

  return { test, failure, running: starting || (test !== null && !isTerminal(test)), start, reset };
}
