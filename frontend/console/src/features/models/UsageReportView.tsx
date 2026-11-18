/**
 * File: UsageReportView.tsx
 * Added 2026-11-12 (build-llm-provider-settings). LLM tokens and cost for a UTC date range: from/to date
 * pickers (default the last 30 days, at most 366), a grouping chosen by the caller, a scannable table and a
 * totals row. Used by the project Usage tab (one project, by model and by user) and the Models page (tenant,
 * by project and model).
 */
import { useEffect, useState } from 'react';
import { Pager, usePaging } from '@/shared/ui/Pager';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { UsageGroup, UsageReport } from '@/shared/api/IUsageClient';
import { Alert, EmptyState, ReadOnlyNote } from '@/shared/ui';

/** The widest range the server accepts, in days. */
export const MAX_RANGE_DAYS = 366;

/** Formats a Date as a UTC yyyy-MM-dd string. */
export function isoDay(d: Date): string {
  return d.toISOString().slice(0, 10);
}

/** Today minus `days`, as a UTC yyyy-MM-dd string. */
export function daysAgo(days: number, now: Date = new Date()): string {
  return isoDay(new Date(now.getTime() - days * 86_400_000));
}

/**
 * Checks a range the way the server does, so the user sees why before a request is sent.
 * @returns A message, or null when the range is valid.
 */
export function rangeError(from: string, to: string): string | null {
  if (!from || !to) return 'Choose both dates.';
  const f = Date.parse(`${from}T00:00:00Z`);
  const t = Date.parse(`${to}T00:00:00Z`);
  if (Number.isNaN(f) || Number.isNaN(t)) return 'Choose valid dates.';
  if (f > t) return 'The start date must be on or before the end date.';
  if ((t - f) / 86_400_000 + 1 > MAX_RANGE_DAYS) return `The range can be at most ${MAX_RANGE_DAYS} days.`;
  return null;
}

/** One column of the table: header text, how to read a cell, and whether it is numeric. */
interface Column {
  header: string;
  numeric?: boolean;
  cell(row: UsageReport['rows'][number]): string;
}

/** The label for a dimension column. */
const DIMENSION_COLUMNS: Record<UsageGroup, Column> = {
  project: { header: 'Project', cell: (r) => r.projectName ?? r.projectId ?? 'Unattributed' },
  user: { header: 'User', cell: (r) => r.userDisplayName ?? r.userId ?? 'Unattributed' },
  model: { header: 'Model', cell: (r) => (r.model ? `${r.provider ?? ''} ${r.model}`.trim() : 'Unknown') },
  day: { header: 'Day', cell: (r) => r.day ?? '' },
};

/** Formats a USD amount. */
const usd = (n: number): string => `$${n.toFixed(4)}`;

/**
 * The usage report with its date range controls.
 * @param props `groupBy` is the grouping to request; `projectId` limits to one project; `label` names the region.
 * @remarks
 * Steps:
 * 1. Start with the last 30 days; validate the range (to >= from, at most 366 days) before any request.
 * 2. GET the report with from, to, groupBy and the optional projectId; ignore a stale response.
 * 3. A 403 shows a read-only note; other failures an alert; an empty result an empty state.
 * 4. Render one column per grouped dimension, then prompt, completion, cost and calls, with a totals row.
 */
export function UsageReportView({ groupBy, projectId, label }: { groupBy: readonly UsageGroup[]; projectId?: string; label: string }) {
  const { usageClient } = useClients();
  const [from, setFrom] = useState(() => daysAgo(29));
  const [to, setTo] = useState(() => isoDay(new Date()));
  const [report, setReport] = useState<UsageReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const invalid = rangeError(from, to);
  const groupKey = groupBy.join(',');
  const paging = usePaging(report?.rows.length ?? 0, { paramPrefix: `${label.replace(/\W+/g, '-').toLowerCase()}-`, resetKey: `${from}|${to}|${groupKey}|${projectId ?? ''}` });

  useEffect(() => {
    if (invalid) return;
    let cancelled = false;
    setLoading(true);
    setError(null);
    usageClient
      .getUsage({ from, to, projectId, groupBy: groupKey.split(',') as UsageGroup[] })
      .then((r) => {
        if (!cancelled) setReport(r);
      })
      .catch((e: unknown) => {
        if (!cancelled) setError(e instanceof ApiError ? e : new ApiError('Failed to load usage.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [usageClient, from, to, projectId, groupKey, invalid]);

  const columns: Column[] = [
    ...groupKey.split(',').map((g) => DIMENSION_COLUMNS[g as UsageGroup]),
    { header: 'Prompt tokens', numeric: true, cell: (r) => r.promptTokens.toLocaleString() },
    { header: 'Completion tokens', numeric: true, cell: (r) => r.completionTokens.toLocaleString() },
    { header: 'Cost (USD)', numeric: true, cell: (r) => usd(r.costUsd) },
    { header: 'Calls', numeric: true, cell: (r) => r.callCount.toLocaleString() },
  ];
  const dimensionCount = groupKey.split(',').length;

  return (
    <section aria-label={label} className="flex flex-col gap-3">
      <div className="flex flex-wrap items-end gap-3">
        <div>
          <label className="field-label" htmlFor={`usage-from-${label}`}>
            From
          </label>
          <input id={`usage-from-${label}`} type="date" className="field-input" value={from} max={to || undefined} onChange={(e) => setFrom(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor={`usage-to-${label}`}>
            To
          </label>
          <input id={`usage-to-${label}`} type="date" className="field-input" value={to} min={from || undefined} onChange={(e) => setTo(e.target.value)} />
        </div>
        <p className="pb-2 text-xs text-ink-muted">UTC days, up to {MAX_RANGE_DAYS}.</p>
      </div>
      {invalid && (
        <p className="text-sm text-danger" role="alert">
          {invalid}
        </p>
      )}
      {!invalid && loading && <p className="text-sm text-ink-soft">Loading usage…</p>}
      {!invalid && error?.kind === 'forbidden' && <ReadOnlyNote>Your personas do not allow viewing usage.</ReadOnlyNote>}
      {!invalid && error && error.kind !== 'forbidden' && <Alert tone="danger">{error.message}</Alert>}
      {!invalid && !loading && !error && report && report.rows.length === 0 && (
        <EmptyState title="No usage in this range" description="No LLM calls were recorded for these days." />
      )}
      {!invalid && !loading && !error && report && report.rows.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">{label}</caption>
            <thead>
              <tr>
                {columns.map((c) => (
                  <th key={c.header} scope="col" className={c.numeric ? 'text-right' : undefined}>
                    {c.header}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {paging.slice(report.rows).map((r, i) => (
                <tr key={i}>
                  {columns.map((c) => (
                    <td key={c.header} className={c.numeric ? 'text-right tabular-nums' : undefined}>
                      {c.cell(r)}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr className="font-semibold">
                <th scope="row" colSpan={dimensionCount} className="px-3 py-2 text-left">
                  Total
                </th>
                <td className="px-3 py-2 text-right tabular-nums">{report.totals.promptTokens.toLocaleString()}</td>
                <td className="px-3 py-2 text-right tabular-nums">{report.totals.completionTokens.toLocaleString()}</td>
                <td className="px-3 py-2 text-right tabular-nums">{usd(report.totals.costUsd)}</td>
                <td className="px-3 py-2 text-right tabular-nums">{report.totals.callCount.toLocaleString()}</td>
              </tr>
            </tfoot>
          </table>
          <Pager paging={paging} label={`${label} pages`} className="border-t border-line px-3" />
        </div>
      )}
    </section>
  );
}
