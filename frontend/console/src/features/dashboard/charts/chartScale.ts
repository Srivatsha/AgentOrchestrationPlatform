/**
 * File: chartScale.ts
 * Pure helpers for the Dashboard's hand-drawn charts: "nice" axis tick values, a linear scale from a value to a pixel position,
 * date labels from a UTC `yyyy-MM-dd` day (no time zone surprises), and which labels to keep when there are too many to read.
 * No React and no DOM, so the maths is tested directly.
 */

/** Short month names, indexed by month number minus one. */
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** The axis a chart draws: its ticks and the top value they reach. */
export interface NiceAxis {
  /** Tick values from 0 up to `max`, evenly spaced. */
  readonly ticks: readonly number[];
  /** The last tick: the axis never ends below the data. */
  readonly max: number;
}

/**
 * Chooses round tick values for a value axis that starts at zero.
 * @param dataMax The largest value to plot (zero or negative gives a 0..1 axis).
 * @param targetTicks About how many intervals to aim for (default 4).
 * @returns Ticks at a step of 1, 2, 5 or 10 times a power of ten, reaching at least `dataMax`.
 * @remarks Steps: take the raw step `dataMax / targetTicks`; round it up to 1, 2, 5 or 10 times its power of ten; count steps until the top covers the data.
 */
export function niceAxis(dataMax: number, targetTicks = 4): NiceAxis {
  if (!(dataMax > 0)) return { ticks: [0, 1], max: 1 };
  const raw = dataMax / targetTicks;
  const power = Math.pow(10, Math.floor(Math.log10(raw)));
  const fraction = raw / power;
  const step = (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10) * power;
  const count = Math.ceil(dataMax / step - 1e-9);
  const ticks = Array.from({ length: count + 1 }, (_, i) => Number((i * step).toPrecision(12)));
  return { ticks, max: ticks[ticks.length - 1] };
}

/**
 * Maps a value to a pixel position.
 * @param value The value.
 * @param max The axis top (value mapped to `top`); zero maps to `bottom`.
 * @param bottom The pixel position of zero.
 * @param top The pixel position of `max`.
 * @returns The pixel position, linear in `value`.
 */
export function scaleY(value: number, max: number, bottom: number, top: number): number {
  return max <= 0 ? bottom : bottom - (value / max) * (bottom - top);
}

/**
 * Formats a UTC day for an axis or tooltip.
 * @param day A `yyyy-MM-dd` string.
 * @returns For example `Nov 24`; the input unchanged when it is not in that shape.
 */
export function formatDay(day: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!m) return day;
  return `${MONTHS[Number(m[2]) - 1] ?? m[2]} ${Number(m[3])}`;
}

/**
 * Picks which day labels to draw so they do not collide.
 * @param count How many days there are.
 * @param maxLabels The most labels to show (default 7).
 * @returns The indexes to label: every n-th day starting with the first.
 */
export function labelIndexes(count: number, maxLabels = 7): number[] {
  const every = Math.max(1, Math.ceil(count / maxLabels));
  return Array.from({ length: count }, (_, i) => i).filter((i) => i % every === 0);
}

/**
 * Formats a dollar amount for an axis or a total.
 * @param usd The amount.
 * @param fractionDigits Digits after the point (default 2).
 * @returns For example `$12.40`.
 */
export function formatUsd(usd: number, fractionDigits = 2): string {
  return `$${usd.toFixed(fractionDigits)}`;
}
