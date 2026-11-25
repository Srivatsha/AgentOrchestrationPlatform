/**
 * File: useRunCountsLast7Days.ts
 * Added 2026-11-24 (build-console-polish part 3, step 2). One concern: how many runs each workflow had in the last 7 days, counted
 * from the existing runs list (`IWorkflowRunReadClient.listRuns`, already filtered server-side by project and start date). The
 * list is read page by page up to a fixed cap; when the cap is hit the counts are marked partial so the page can show "n+"
 * rather than a number that may be too low. A failed read leaves the counts unavailable (the column shows a dash).
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';

/** Runs requested per page. */
const RUN_PAGE_SIZE = 100;
/** Pages read at most, so one list view never fans out into an unbounded number of requests. */
const MAX_RUN_PAGES = 10;
/** The window, in days. */
const WINDOW_DAYS = 7;

/** What the hook returns. */
export interface RunCounts {
  /** Runs per workflow id; null while loading or when the read failed. */
  counts: ReadonlyMap<string, number> | null;
  /** True when the page cap was reached, so a count may be higher than shown. */
  partial: boolean;
}

/**
 * Counts the last 7 days of runs per workflow.
 * @param projectId Restrict to one project; null = all projects the caller can reach.
 * @returns The counts (or null) and whether they are partial.
 * @remarks
 * Steps:
 * 1. Ask for runs started since seven days ago, for the project, page by page.
 * 2. Add each run to its workflow's count; stop at the last page or the page cap (then mark partial).
 * 3. Ignore a reply that arrives after the project changed; a failure leaves the counts null.
 */
export function useRunCountsLast7Days(projectId: string | null): RunCounts {
  const { workflowRunReadClient } = useClients();
  const [state, setState] = useState<RunCounts>({ counts: null, partial: false });

  useEffect(() => {
    let cancelled = false;
    setState({ counts: null, partial: false });
    const from = new Date(Date.now() - WINDOW_DAYS * 24 * 60 * 60 * 1000).toISOString();
    const counts = new Map<string, number>();

    (async () => {
      let cursor: string | null = null;
      let pages = 0;
      let partial = false;
      do {
        const page = await workflowRunReadClient.listRuns(cursor, RUN_PAGE_SIZE, { projectId, from });
        for (const run of page.items) {
          if (run.workflowId) counts.set(run.workflowId, (counts.get(run.workflowId) ?? 0) + 1);
        }
        cursor = page.nextCursor;
        pages += 1;
        if (cursor && pages >= MAX_RUN_PAGES) {
          partial = true;
          cursor = null;
        }
      } while (cursor);
      if (!cancelled) setState({ counts, partial });
    })().catch(() => {
      if (!cancelled) setState({ counts: null, partial: false });
    });

    return () => {
      cancelled = true;
    };
  }, [workflowRunReadClient, projectId]);

  return state;
}
