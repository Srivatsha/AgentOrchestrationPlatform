/**
 * File: LinkLoginCheck.tsx
 * Added 2026-11-27 (build-project-connections-b, link login read-only rule). The login status line and the "Check this login" button of
 * the project link approval panel. A project link's login must be read-only, like the connection's own: this shows the last check in plain
 * words (read-only, can change data, could not be checked fully, not checked yet), lets an approver start a new check, shows "Checking the
 * login..." while the job runs and then asks the panel to reload the view. A check that cannot start says why in a sentence. A connection
 * that is not relational shows nothing at all. Nothing here holds a user name, password or vault path.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { LinkLoginCannotCheckCode, LinkLoginCheck, LinkLoginVerdict } from '@/shared/api/IProjectLinksClient';
import { Button } from '@/shared/ui';

/** The plain reason a check cannot start, by code (NOT_RELATIONAL shows nothing, so it has no sentence). */
export const CANNOT_CHECK_WORDS: Record<Exclude<LinkLoginCannotCheckCode, 'NOT_RELATIONAL'>, string> = {
  JOB_OPEN: 'Another check or test is running on this connection. Try again in a minute.',
  CONNECTION_NOT_ACTIVE: 'The connection must be approved first.',
  LINK_LOGIN_NOT_AVAILABLE: 'This request has no login to check.',
  CONNECTION_ARCHIVED: 'The connection is archived.',
};

/** The status words and theme colour of each verdict. */
const VERDICT: Record<LinkLoginVerdict, { text: string; tone: string }> = {
  readOnly: { text: 'read-only', tone: 'text-success' },
  canWrite: { text: 'can change data', tone: 'text-danger' },
  unchecked: { text: 'could not be checked fully', tone: 'text-warning' },
  notChecked: { text: 'not checked yet', tone: 'text-ink-soft' },
};

/**
 * Words a refusal of the check request.
 * @param e The failure.
 * @returns A plain sentence.
 * @remarks Steps: 429 (either limit) says to wait; 503 says the check cannot run now; a 409 or 404 shows the server's sentence, else a fixed one; anything else is generic.
 */
export function describeCheckFailure(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.status === 429) return 'Too many checks just now. Wait a few minutes and try again.';
    if (e.status === 503) return 'The login check cannot run right now. Try again in a minute.';
    if (e.code && e.code in CANNOT_CHECK_WORDS) return CANNOT_CHECK_WORDS[e.code as keyof typeof CANNOT_CHECK_WORDS];
    if (e.status === 404) return 'That request was not found. It may have been decided. Refresh and try again.';
    if (e.detail && e.detail.trim() !== '') return e.detail;
  }
  return 'Could not check the login. Try again.';
}

/**
 * The status line and Check button.
 * @param props The revision, its login check as the view reported it, the poll interval and the reload callback.
 * @returns The line and button, or nothing for a connection that is not relational.
 * @remarks
 * Steps:
 * 1. NOT_RELATIONAL (or no check data) renders nothing.
 * 2. Show "Login: <verdict> (checked <when>)" in the verdict's theme colour.
 * 3. Check this login posts a request (202); a refusal is worded and nothing starts.
 * 4. Poll the job every `pollMs` until Completed, Failed or Expired, then call `onFinished` so the panel re-fetches the view; a failed poll is worded and polling stops.
 * 5. While a job runs (ours or one the view reports open) the button reads "Checking the login..." and is off.
 */
export function LinkLoginCheckLine({ revisionId, check, pollMs = 1500, onFinished }: { revisionId: string; check: LinkLoginCheck | undefined; pollMs?: number; onFinished(): void }) {
  const { projectLinksClient } = useClients();
  const [jobId, setJobId] = useState<string | null>(null);
  const [starting, setStarting] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [tick, setTick] = useState(0);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    if (!jobId) return undefined;
    const handle = window.setTimeout(() => {
      projectLinksClient
        .getLoginCheck(revisionId, jobId)
        .then((j) => {
          if (!alive.current) return;
          if (j.status === 'Pending' || j.status === 'Running') {
            setTick((t) => t + 1);
            return;
          }
          setJobId(null);
          if (j.status === 'Failed' || j.status === 'Expired') setFailure(j.message && j.message.trim() !== '' ? j.message : 'The check did not finish. Try again.');
          onFinished();
        })
        .catch((e: unknown) => {
          if (!alive.current) return;
          setJobId(null);
          setFailure(describeCheckFailure(e));
        });
    }, pollMs);
    return () => window.clearTimeout(handle);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [jobId, tick, revisionId, projectLinksClient, pollMs]);

  const start = useCallback(async () => {
    setFailure(null);
    setStarting(true);
    try {
      const { jobId: id } = await projectLinksClient.requestLoginCheck(revisionId);
      if (alive.current) setJobId(id);
    } catch (e) {
      if (alive.current) {
        setFailure(describeCheckFailure(e));
        // A 409 means the view is out of date (a job opened, the connection changed): show the fresh reason.
        if (e instanceof ApiError && e.status === 409) onFinished();
      }
    } finally {
      if (alive.current) setStarting(false);
    }
  }, [projectLinksClient, revisionId, onFinished]);

  if (!check || check.cannotCheckCode === 'NOT_RELATIONAL') return null;
  const verdict = VERDICT[check.verdict] ?? VERDICT.notChecked;
  const when = check.checkedAt ? new Date(check.checkedAt).toLocaleString() : null;
  const running = starting || jobId !== null || check.jobOpen;
  const reason = !running && check.cannotCheckCode && check.cannotCheckCode !== 'JOB_OPEN' ? CANNOT_CHECK_WORDS[check.cannotCheckCode] : null;
  const jobOpenReason = !running && check.cannotCheckCode === 'JOB_OPEN' ? CANNOT_CHECK_WORDS.JOB_OPEN : null;
  return (
    <div className="flex flex-col gap-1" data-testid="login-check">
      <div className="flex flex-wrap items-center gap-3">
        <p className="text-sm" data-testid="login-check-status">
          <span className="text-ink-soft">Login: </span>
          <strong className={verdict.tone}>{verdict.text}</strong>
          {when && check.verdict !== 'notChecked' && <span className="text-ink-soft">{` (checked ${when})`}</span>}
        </p>
        <Button disabled={running || !check.canCheck} onClick={() => void start()}>
          {running ? 'Checking the login…' : 'Check this login'}
        </Button>
      </div>
      {(reason ?? jobOpenReason) && (
        <p className="text-xs text-ink-soft" data-testid="login-check-reason">
          {reason ?? jobOpenReason}
        </p>
      )}
      {failure && (
        <p role="alert" className="text-sm text-danger" data-testid="login-check-failure">
          {failure}
        </p>
      )}
    </div>
  );
}
