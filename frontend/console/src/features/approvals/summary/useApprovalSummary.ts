/**
 * File: useApprovalSummary.ts
 * One hook, one concern: the Approvals summary (cards and tab badges) for the project in the URL. It reads `GET /api/v1/approvals/summary` for that project (null =
 * All projects) with the start of the user's week, repeats every 30 seconds while the page is visible, and exposes `refresh` for right after a decision.
 * A 404 (a project the caller cannot reach, or a missing one) is exposed as `notFound` and never as data. Any other failure keeps the last numbers.
 */
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ApprovalSummary } from '@/shared/api/types';
import { startOfWeekLocal } from './weekWindow';

/** How often the summary is read while the page is visible. */
export const APPROVAL_SUMMARY_POLL_MS = 30_000;

/** What {@link useApprovalSummary} returns. */
export interface UseApprovalSummaryResult {
  /** The latest summary for the project, or null before the first read or after a not-found. */
  summary: ApprovalSummary | null;
  /** True when the server said the project does not exist for this caller. */
  notFound: boolean;
  /** The start of the week used (local Monday 00:00), also the "since" of the Completed-this-week list. */
  weekStart: Date;
  /** Reads the summary now. */
  refresh(): void;
}

/**
 * Reads the summary for a project, repeating while the page is visible.
 * @param projectId The project in the URL, or null for All projects.
 * @param enabled False when the user may not use approvals (nothing is requested).
 * @param pollMs The interval (tests shorten it).
 * @returns The summary, the not-found flag, the week start and `refresh`.
 * @remarks
 * Steps:
 * 1. Work out the week start once per mount.
 * 2. Read now, and on a timer while the document is visible; a project change reads again and clears the old numbers.
 * 3. Ignore a response that arrives after a newer read; a 404 sets `notFound`; other failures keep what is shown.
 */
export function useApprovalSummary(projectId: string | null, enabled = true, pollMs = APPROVAL_SUMMARY_POLL_MS): UseApprovalSummaryResult {
  const { approvalClient } = useClients();
  const weekStart = useMemo(() => startOfWeekLocal(new Date()), []);
  const [summary, setSummary] = useState<ApprovalSummary | null>(null);
  const [notFound, setNotFound] = useState(false);
  const latest = useRef(0);

  const refresh = useCallback(() => {
    if (!enabled) return;
    const mine = ++latest.current;
    approvalClient
      .getSummary(projectId, weekStart)
      .then((s) => {
        if (mine !== latest.current) return;
        setNotFound(false);
        setSummary(s);
      })
      .catch((e: unknown) => {
        if (mine !== latest.current) return;
        if (e instanceof ApiError && e.kind === 'not-found') {
          setSummary(null);
          setNotFound(true);
        }
      });
  }, [approvalClient, enabled, projectId, weekStart]);

  useEffect(() => {
    setSummary(null);
    setNotFound(false);
    if (!enabled) return undefined;
    refresh();
    const timer = window.setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, pollMs);
    return () => {
      latest.current += 1;
      window.clearInterval(timer);
    };
  }, [enabled, refresh, pollMs]);

  return { summary, notFound, weekStart, refresh };
}
