/**
 * File: useRelationalJob.ts
 * Added 2026-11-19 (build-connection-wizard part B). One hook for the SQL Server Test and Discover jobs, in the wizard and on the
 * connection's Test tab: it posts the request (202), polls the job until it is Completed, Failed or Expired, and words the
 * refusals (an open job, the rate limit). The Platform API never connects to the database: a job is a row a Runner claims and
 * runs in the execution zone. Polling stops on a terminal state and when the component unmounts.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RelationalJob } from '@/shared/api/IConnectionWizardClient';
import { describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';
import { RELATIONAL_JOB_OPEN_MESSAGE, RELATIONAL_RATE_LIMIT_MESSAGE, isJobOpen } from './relationalMessages';

/** What the hook returns. */
export interface RelationalJobState {
  /** The latest state of the job, or null before one was requested. */
  job: RelationalJob | null;
  /** The last refusal or read failure, or null. */
  failure: FrameworkFailure | null;
  /** True from the request until the job is finished. */
  running: boolean;
  /** Requests a job of the given kind for the connection. */
  start(connectionId: string, kind: 'test' | 'discover'): Promise<void>;
}

/**
 * Runs and polls relational jobs.
 * @param pollMs The poll interval in milliseconds (tests shorten it).
 * @returns The job state and its action.
 * @remarks
 * Steps:
 * 1. start posts the request; a 409 or 429 is worded and nothing runs.
 * 2. After a 202, poll `getRelationalJob` every `pollMs` until the status is not Pending or Running; a failed poll is shown and polling stops.
 * 3. Unmounting stops the polling (no state is set afterwards).
 */
export function useRelationalJob(pollMs = 1500): RelationalJobState {
  const { connectionWizardClient } = useClients();
  const [job, setJob] = useState<RelationalJob | null>(null);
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

  const openJobId = job && isJobOpen(job) ? job.jobId : null;
  useEffect(() => {
    if (!openJobId || !connectionId) return undefined;
    const handle = window.setTimeout(() => {
      connectionWizardClient
        .getRelationalJob(connectionId, openJobId)
        .then((j) => {
          if (alive.current) setJob(j);
        })
        .catch((e: unknown) => {
          if (alive.current) {
            setFailure(describeFrameworkFailure(e, 'read the result'));
            setJob(null);
          }
        });
    }, pollMs);
    return () => window.clearTimeout(handle);
  }, [openJobId, job, connectionId, connectionWizardClient, pollMs]);

  const start = useCallback(
    async (id: string, kind: 'test' | 'discover') => {
      setFailure(null);
      setJob(null);
      setStarting(true);
      setConnectionId(id);
      try {
        const requested = await connectionWizardClient.requestRelationalJob(id, kind);
        if (alive.current) setJob(requested);
      } catch (e) {
        if (!alive.current) return;
        if (e instanceof ApiError && (e.code === 'TEST_RATE_LIMITED' || e.status === 429)) {
          setFailure({ kind: 'unknown', message: RELATIONAL_RATE_LIMIT_MESSAGE, reload: false, problems: [] });
        } else if (e instanceof ApiError && e.status === 409) {
          setFailure({ kind: 'conflict', message: RELATIONAL_JOB_OPEN_MESSAGE, reload: false, problems: [] });
        } else {
          setFailure(describeFrameworkFailure(e, kind === 'test' ? 'request a test' : 'request a discovery'));
        }
      } finally {
        if (alive.current) setStarting(false);
      }
    },
    [connectionWizardClient],
  );

  return { job, failure, running: starting || (job !== null && isJobOpen(job)), start };
}
