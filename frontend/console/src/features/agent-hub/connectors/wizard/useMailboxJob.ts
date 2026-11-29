/**
 * File: useMailboxJob.ts
 * Added 2026-11-20 (build-email-intake). One hook for the mailbox Test and Discover jobs, in the wizard and on the connection's
 * Test tab: it posts the request (202), polls the job until it is Completed or Expired, and words the refusals (an open job, the
 * rate limit). The Platform API never connects to a mail server: a job is a row a Runner claims and runs in the execution zone.
 * Polling stops on a terminal state and when the component unmounts. Same shape as `useRelationalJob`.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { MailboxJob } from '@/shared/api/IIntakeClient';
import { describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';
import { MAILBOX_JOB_OPEN_MESSAGE, MAILBOX_RATE_LIMIT_MESSAGE, SEND_TEST_RATE_LIMIT_MESSAGE, isMailboxJobOpen } from './mailboxMessages';

/** What the hook returns. */
export interface MailboxJobState {
  /** The latest state of the job, or null before one was requested. */
  job: MailboxJob | null;
  /** The last refusal or read failure, or null. */
  failure: FrameworkFailure | null;
  /** True from the request until the job is finished. */
  running: boolean;
  /** Requests a job of the given kind for the connection. */
  start(connectionId: string, kind: 'test' | 'discover' | 'sendTest'): Promise<void>;
}

/**
 * Runs and polls mailbox jobs.
 * @param pollMs The poll interval in milliseconds (tests shorten it).
 * @returns The job state and its action.
 * @remarks
 * Steps:
 * 1. start posts the request; a 409 or 429 is worded and nothing runs (a sendTest 409 shows the server's own `message` sentence; a sendTest 429 TEST_RATE_LIMITED shows it too, else the fixed sentence that a test email is already being sent).
 * 2. After a 202, poll `getMailboxJob` every `pollMs` until the status is not Pending or Running; a failed poll is shown and polling stops.
 * 3. Unmounting stops the polling (no state is set afterwards).
 */
export function useMailboxJob(pollMs = 1500): MailboxJobState {
  const { intakeClient } = useClients();
  const [job, setJob] = useState<MailboxJob | null>(null);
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

  const openJobId = job && isMailboxJobOpen(job) ? job.jobId : null;
  useEffect(() => {
    if (!openJobId || !connectionId) return undefined;
    const handle = window.setTimeout(() => {
      intakeClient
        .getMailboxJob(connectionId, openJobId)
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
  }, [openJobId, job, connectionId, intakeClient, pollMs]);

  const start = useCallback(
    async (id: string, kind: 'test' | 'discover' | 'sendTest') => {
      setFailure(null);
      setJob(null);
      setStarting(true);
      setConnectionId(id);
      try {
        const requested = await intakeClient.requestMailboxJob(id, kind);
        if (alive.current) setJob(requested);
      } catch (e) {
        if (!alive.current) return;
        if (kind === 'sendTest' && e instanceof ApiError && e.status === 409 && e.problemMessage) {
          setFailure({ kind: 'conflict', message: e.problemMessage, reload: false, problems: [] });
        } else if (kind === 'sendTest' && e instanceof ApiError && (e.status === 429 || e.code === 'TEST_RATE_LIMITED')) {
          setFailure({ kind: 'unknown', message: e.problemMessage ?? SEND_TEST_RATE_LIMIT_MESSAGE, reload: false, problems: [] });
        } else if (e instanceof ApiError && (e.code === 'TEST_RATE_LIMITED' || e.status === 429)) {
          setFailure({ kind: 'unknown', message: MAILBOX_RATE_LIMIT_MESSAGE, reload: false, problems: [] });
        } else if (e instanceof ApiError && e.status === 409) {
          setFailure({ kind: 'conflict', message: MAILBOX_JOB_OPEN_MESSAGE, reload: false, problems: [] });
        } else {
          setFailure(describeFrameworkFailure(e, kind === 'test' ? 'request a test' : kind === 'sendTest' ? 'send a test email' : 'request a folder list'));
        }
      } finally {
        if (alive.current) setStarting(false);
      }
    },
    [intakeClient],
  );

  return { job, failure, running: starting || (job !== null && isMailboxJobOpen(job)), start };
}
