/**
 * File: runFilters.ts
 * Pure helpers that turn the Runs page's URL query string into the server-side `RunListFilter`
 * and back. The filters live in the URL (a link or a Back from a run restores them exactly);
 * nothing here touches React, so it is unit-tested directly.
 *
 * URL parameters: `status`, `workflowId`, `projectId`, `from`, `to` (dates as `YYYY-MM-DD`, in the
 * viewer's local time). An absent `projectId` is the explicit "All projects".
 */
import type { RunListFilter, RunStatus } from '@/shared/api/types';

/** Every run status, in lifecycle order, for the status filter's options. */
export const RUN_STATUS_OPTIONS: readonly RunStatus[] = [
  'Queued',
  'Dispatched',
  'Running',
  'Paused',
  'Retrying',
  'Completed',
  'Failed',
  'Cancelled',
];

/** The filter values exactly as held in the URL (dates are local `YYYY-MM-DD`). */
export interface RunFilterParams {
  status: string;
  workflowId: string;
  projectId: string;
  from: string;
  to: string;
}

/** Reads the filter out of a query string; unset parameters are empty strings. */
export function readFilterParams(params: URLSearchParams): RunFilterParams {
  const status = params.get('status') ?? '';
  return {
    // An unknown status in a hand-edited URL is dropped rather than sent to the server as a 400.
    status: (RUN_STATUS_OPTIONS as readonly string[]).includes(status) ? status : '',
    workflowId: params.get('workflowId') ?? '',
    projectId: params.get('projectId') ?? '',
    from: params.get('from') ?? '',
    to: params.get('to') ?? '',
  };
}

/**
 * Returns a copy of `params` with one filter set (or removed when `value` is empty), leaving every
 * other parameter (such as a project page's `tab`) untouched.
 */
export function withFilterParam(params: URLSearchParams, key: keyof RunFilterParams, value: string): URLSearchParams {
  const next = new URLSearchParams(params);
  if (value) next.set(key, value);
  else next.delete(key);
  return next;
}

/** Midnight at the start of local day `yyyy-mm-dd`, as an ISO instant; null if unreadable. */
function startOfLocalDayIso(day: string): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!match) return null;
  return new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3])).toISOString();
}

/** Midnight at the start of the local day AFTER `yyyy-mm-dd`, as an ISO instant; null if unreadable. */
function startOfNextLocalDayIso(day: string): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!match) return null;
  return new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]) + 1).toISOString();
}

/**
 * Converts URL filter values into the server-side filter. The Gateway's window is
 * `from` inclusive, `to` exclusive, so a person's inclusive "to" day becomes the start of the next day.
 * @param p The values read from the URL.
 * @param lockedProjectId When a project's own Runs tab embeds the list, that project overrides the URL.
 */
export function toRunListFilter(p: RunFilterParams, lockedProjectId: string | null = null): RunListFilter {
  return {
    projectId: lockedProjectId ?? (p.projectId || null),
    status: (p.status || null) as RunStatus | null,
    workflowId: p.workflowId || null,
    from: p.from ? startOfLocalDayIso(p.from) : null,
    to: p.to ? startOfNextLocalDayIso(p.to) : null,
  };
}

/** A message when the date range is back to front (the Gateway would answer 400), else null. */
export function dateRangeProblem(p: RunFilterParams): string | null {
  if (p.from && p.to && p.from > p.to) return '"From" is after "To". Pick a start that is on or before the end.';
  return null;
}
