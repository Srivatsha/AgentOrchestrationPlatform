/**
 * File: KpiTile.tsx
 * One Dashboard key figure in the approved mockup's shape: small uppercase label, big number, one line of
 * context beneath. `attention` adds the accent bar on the left edge for a figure that needs a person. Tokens only.
 * (The icon-badge `StatTile` stays for the Projects page.)
 */
import type { ReactNode } from 'react';

/**
 * One key-figure card.
 * @param props.label The figure's name.
 * @param props.value The headline number or text.
 * @param props.sub The context line (what the number covers, or what is not covered by the filters).
 * @param props.icon Optional decorative line icon (size 14) before the label; the label stays.
 * @param props.attention Draws the accent bar on the left when the figure needs action.
 * @returns The card.
 */
export function KpiTile({ label, value, sub, attention = false, icon }: { label: string; value: ReactNode; sub?: ReactNode; attention?: boolean; icon?: ReactNode }) {
  return (
    <article className={`card grid gap-0.5 px-4 py-3.5 ${attention ? 'border-l-4 border-l-accent' : ''}`} data-testid="kpi-tile">
      <span className="flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-ink-muted">
        {icon && (
          <span aria-hidden="true" className={attention ? 'text-accent' : undefined}>
            {icon}
          </span>
        )}
        {label}
      </span>
      <b className="font-display text-2xl font-bold tabular-nums text-ink">{value}</b>
      {sub && <span className="text-xs text-ink-soft">{sub}</span>}
    </article>
  );
}
