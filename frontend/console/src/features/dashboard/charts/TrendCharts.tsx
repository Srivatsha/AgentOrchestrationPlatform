/**
 * File: TrendCharts.tsx
 * The Dashboard's two trend charts, hand-drawn as responsive SVG (a viewBox scaled to the card's width; no chart library):
 *  - "Runs per day by outcome": stacked bars, completed (success colour), failed (danger) and cancelled (muted ink), one bar per UTC day.
 *  - "LLM cost per day": a line in the accent colour, with the period total beside the title.
 * Both axes are drawn to scale with round tick values and thinned date labels. Each day is a focusable column: hovering or tabbing to it
 * shows a tooltip with that day's figures, and its accessible name carries the same summary for screen readers. A period with no data
 * shows a plain sentence instead of an empty plot, and a failed load shows its own message without touching the other cards.
 * Every colour is a theme token (`fill-success`, `stroke-accent` and so on), so both themes work from the token file alone.
 */
import { useState, type ReactNode } from 'react';
import type { DashboardDay } from '@/shared/api/IDashboardClient';
import { formatDay, formatUsd, labelIndexes, niceAxis, scaleY } from './chartScale';

/** Drawing space of every chart (the SVG scales to its container). */
const W = 600;
const H = 240;
/** Plot area inside it: left room for the value labels, bottom room for the dates. */
const PLOT = { left: 48, right: 592, top: 12, bottom: 206 } as const;

/** Props shared by the two charts. */
export interface TrendChartProps {
  /** The days to draw, oldest first (a zero-filled series from the server). */
  readonly days: readonly DashboardDay[];
  /** True while the data loads. */
  readonly isLoading: boolean;
  /** True when the load failed. */
  readonly failed: boolean;
  /** An honest note about the period shown (for example when "Today" is picked), or omit. */
  readonly caption?: string;
}

/** A titled card in the Dashboard's card style, with optional text at the right of its heading. */
function TrendCard({ title, aside, caption, children }: { title: string; aside?: ReactNode; caption?: string; children: ReactNode }) {
  return (
    <section aria-label={title} className="min-w-0 rounded-lg border border-line bg-surface shadow-sm">
      <h2 className="flex items-center gap-3 border-b border-line px-4 py-3 text-[15px] font-semibold text-ink">
        {title}
        {aside && <span className="ml-auto text-sm font-semibold tabular-nums text-ink-soft">{aside}</span>}
      </h2>
      {caption && <p className="px-4 pt-2 text-xs text-ink-muted">{caption}</p>}
      <div className="px-4 py-3">{children}</div>
    </section>
  );
}

/** The sentence under a card's title when there is nothing to plot. */
function Notice({ children }: { children: ReactNode }) {
  return (
    <p className="py-6 text-sm text-ink-soft" role="status">
      {children}
    </p>
  );
}

/** Horizontal grid lines and the value labels of an axis. */
function YAxis({ ticks, max, format }: { ticks: readonly number[]; max: number; format: (v: number) => string }) {
  return (
    <g aria-hidden="true">
      {ticks.map((t) => {
        const y = scaleY(t, max, PLOT.bottom, PLOT.top);
        return (
          <g key={t}>
            <line x1={PLOT.left} x2={PLOT.right} y1={y} y2={y} className="stroke-line" strokeWidth={1} />
            <text x={PLOT.left - 6} y={y + 4} textAnchor="end" className="fill-ink-soft text-[11px]">
              {format(t)}
            </text>
          </g>
        );
      })}
    </g>
  );
}

/** The thinned date labels along the bottom. */
function XAxis({ days }: { days: readonly DashboardDay[] }) {
  const slot = (PLOT.right - PLOT.left) / days.length;
  return (
    <g aria-hidden="true">
      {labelIndexes(days.length).map((i) => (
        <text key={days[i].date} x={PLOT.left + slot * (i + 0.5)} y={PLOT.bottom + 18} textAnchor="middle" className="fill-ink-soft text-[11px]">
          {formatDay(days[i].date)}
        </text>
      ))}
    </g>
  );
}

/**
 * The shared plot: grid, axes, one focusable column per day, and the tooltip.
 * @param props The days, the axis, the label formatter, what each column draws, and what its tooltip and accessible name say.
 * @returns The chart body (SVG plus tooltip).
 * @remarks
 * Steps:
 * 1. Draw the grid and the value labels, then the date labels.
 * 2. For every day draw a full-height column group that is focusable, named by `describe(day)`, and sets the active day on hover or focus.
 * 3. Show the tooltip for the active day above its column; it clears on leave or blur.
 */
function Plot({
  label,
  days,
  axis,
  format,
  drawDay,
  drawOverlay,
  describe,
  tooltip,
}: {
  label: string;
  days: readonly DashboardDay[];
  axis: { ticks: readonly number[]; max: number };
  format: (v: number) => string;
  drawDay?: (day: DashboardDay, x: number, slot: number) => ReactNode;
  drawOverlay?: ReactNode;
  describe: (day: DashboardDay) => string;
  tooltip: (day: DashboardDay) => ReactNode;
}) {
  const [active, setActive] = useState<number | null>(null);
  const slot = (PLOT.right - PLOT.left) / days.length;
  const activeDay = active === null ? null : days[active];
  const activeLeft = active === null ? 0 : ((PLOT.left + slot * (active + 0.5)) / W) * 100;
  return (
    <div className="relative">
      <svg viewBox={`0 0 ${W} ${H}`} width="100%" role="group" aria-label={label} className="block h-auto w-full">
        <YAxis ticks={axis.ticks} max={axis.max} format={format} />
        <XAxis days={days} />
        {drawOverlay}
        {days.map((day, i) => {
          const x = PLOT.left + slot * i;
          return (
            <g
              key={day.date}
              tabIndex={0}
              role="img"
              aria-label={describe(day)}
              data-testid={`day-${day.date}`}
              className="outline-none [&:focus-visible>.hit]:stroke-accent"
              onMouseEnter={() => setActive(i)}
              onMouseLeave={() => setActive((a) => (a === i ? null : a))}
              onFocus={() => setActive(i)}
              onBlur={() => setActive((a) => (a === i ? null : a))}
            >
              {drawDay?.(day, x, slot)}
              <rect className="hit fill-transparent stroke-transparent" x={x} y={PLOT.top} width={slot} height={PLOT.bottom - PLOT.top} strokeWidth={2} />
            </g>
          );
        })}
      </svg>
      {activeDay && (
        <div
          role="status"
          data-testid="chart-tooltip"
          style={{ left: `${Math.min(Math.max(activeLeft, 12), 88)}%` }}
          className="pointer-events-none absolute top-0 -translate-x-1/2 rounded-md border border-line bg-surface px-2.5 py-1.5 text-xs text-ink shadow-md"
        >
          <b className="block font-semibold">{formatDay(activeDay.date)}</b>
          {tooltip(activeDay)}
        </div>
      )}
    </div>
  );
}

/** Legend swatch plus word, for the outcome colours. */
function Legend() {
  const items = [
    { name: 'Completed', cls: 'bg-success' },
    { name: 'Failed', cls: 'bg-danger' },
    { name: 'Cancelled', cls: 'bg-ink-muted' },
  ];
  return (
    <ul className="mb-1 flex flex-wrap gap-4 text-xs text-ink-soft" aria-label="Legend">
      {items.map((i) => (
        <li key={i.name} className="flex items-center gap-1.5">
          <span aria-hidden="true" className={`inline-block h-2.5 w-2.5 rounded-sm ${i.cls}`} />
          {i.name}
        </li>
      ))}
    </ul>
  );
}

/**
 * The stacked bar chart of runs per day by outcome.
 * @param props See {@link TrendChartProps}.
 * @returns The card, with a loading line, an error line, an empty sentence, or the chart.
 * @remarks Steps: total the three outcomes per day; if the period has none, say so; otherwise scale the axis to the tallest day and stack completed, failed, cancelled from the bottom.
 */
export function RunsPerDayChart({ days, isLoading, failed, caption }: TrendChartProps) {
  const totals = days.map((d) => d.completed + d.failed + d.cancelled);
  const peak = Math.max(0, ...totals);
  const axis = niceAxis(peak);
  const barWidth = (slot: number) => Math.max(2, slot * 0.6);
  return (
    <TrendCard title="Runs per day by outcome" caption={caption}>
      {isLoading ? (
        <Notice>Loading…</Notice>
      ) : failed ? (
        <Notice>Could not load this chart.</Notice>
      ) : peak === 0 ? (
        <Notice>No runs in this period</Notice>
      ) : (
        <>
          <Legend />
          <Plot
            label="Runs per day by outcome, stacked bars"
            days={days}
            axis={axis}
            format={(v) => String(v)}
            describe={(d) => `${formatDay(d.date)}: ${d.completed} completed, ${d.failed} failed, ${d.cancelled} cancelled`}
            tooltip={(d) => (
              <>
                <span className="block">Completed: {d.completed}</span>
                <span className="block">Failed: {d.failed}</span>
                <span className="block">Cancelled: {d.cancelled}</span>
              </>
            )}
            drawDay={(d, x, slot) => {
              const bw = barWidth(slot);
              const bx = x + (slot - bw) / 2;
              let base = PLOT.bottom;
              const segments = [
                { key: 'completed', value: d.completed, cls: 'fill-success' },
                { key: 'failed', value: d.failed, cls: 'fill-danger' },
                { key: 'cancelled', value: d.cancelled, cls: 'fill-ink-muted' },
              ];
              return segments.map((s) => {
                const height = (s.value / axis.max) * (PLOT.bottom - PLOT.top);
                base -= height;
                return s.value > 0 ? <rect key={s.key} data-segment={s.key} x={bx} y={base} width={bw} height={height} className={s.cls} /> : null;
              });
            }}
          />
        </>
      )}
    </TrendCard>
  );
}

/**
 * The line chart of LLM cost per day.
 * @param props See {@link TrendChartProps}.
 * @returns The card, with the period total beside the title.
 * @remarks Steps: sum the cost for the total shown in the title; if every day is zero, say so; otherwise scale the axis to the dearest day and draw the line through each day's centre with a dot per day.
 */
export function CostPerDayChart({ days, isLoading, failed, caption }: TrendChartProps) {
  const total = days.reduce((sum, d) => sum + d.llmCostUsd, 0);
  const axis = niceAxis(Math.max(0, ...days.map((d) => d.llmCostUsd)));
  const slot = days.length > 0 ? (PLOT.right - PLOT.left) / days.length : 0;
  const point = (d: DashboardDay, i: number) => `${PLOT.left + slot * (i + 0.5)},${scaleY(d.llmCostUsd, axis.max, PLOT.bottom, PLOT.top)}`;
  const digits = axis.max < 1 ? 2 : axis.max < 10 ? 1 : 0;
  return (
    <TrendCard title="LLM cost per day" aside={!isLoading && !failed ? `Total ${formatUsd(total)}` : undefined} caption={caption}>
      {isLoading ? (
        <Notice>Loading…</Notice>
      ) : failed ? (
        <Notice>Could not load this chart.</Notice>
      ) : total === 0 ? (
        <Notice>No LLM cost in this period</Notice>
      ) : (
        <Plot
          label="LLM cost per day, line chart"
          days={days}
          axis={axis}
          format={(v) => formatUsd(v, digits)}
          describe={(d) => `${formatDay(d.date)}: ${formatUsd(d.llmCostUsd)} LLM cost`}
          tooltip={(d) => <span className="block">Cost: {formatUsd(d.llmCostUsd)}</span>}
          drawOverlay={<polyline data-testid="cost-line" points={days.map(point).join(' ')} fill="none" strokeWidth={2} strokeLinejoin="round" className="stroke-accent" />}
          drawDay={(d, _x, _slot) => {
            const [cx, cy] = point(d, days.indexOf(d)).split(',');
            return <circle cx={cx} cy={cy} r={3.5} className="fill-accent" />;
          }}
        />
      )}
    </TrendCard>
  );
}
