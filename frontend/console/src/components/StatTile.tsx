/**
 * File: StatTile.tsx
 * One labeled metric card -- the Dashboard's landing-page summary cards. A plain, reusable
 * presentational component: it knows nothing about where its number comes from, so every one of
 * the five Dashboard metric families (runs/approvals/queues/cost/agent activity) renders through
 * the same component rather than five bespoke card layouts. An optional `scope` note says when a card is not filtered by the page's selected project.
 */
import type { ReactNode } from 'react';

/**
 * One labeled metric card.
 * @param props.label The metric name, shown small and uppercase.
 * @param props.value The headline number or text.
 * @param props.sub An optional line under the value.
 * @param props.icon The icon shown in the tinted badge (decorative, hidden from assistive tech).
 * @param props.tone Colors the badge: default, success, warning or danger.
 * @param props.scope An optional note such as "All projects" for a card the page project filter does not apply to.
 * @returns The card.
 * @remarks
 * Steps:
 * 1. Pick the badge color classes for the tone.
 * 2. Render the icon badge, then label, value, optional scope note and optional sub line.
 */
export function StatTile({
  label,
  value,
  sub,
  icon,
  tone = 'default',
  scope,
}: {
  label: string;
  value: ReactNode;
  sub?: ReactNode;
  icon: ReactNode;
  tone?: 'default' | 'success' | 'warning' | 'danger';
  /** Optional scope note (e.g. "All projects") shown under the label when the card ignores the page's project filter. */
  scope?: string;
}) {
  const toneClasses: Record<string, string> = {
    default: 'bg-accent-tint text-accent',
    success: 'bg-success-tint text-success',
    warning: 'bg-warning-tint text-warning',
    danger: 'bg-danger-tint text-danger',
  };

  return (
    <div className="card flex items-start gap-3">
      <span className={`flex h-9 w-9 flex-none items-center justify-center rounded-md ${toneClasses[tone]}`} aria-hidden="true">
        {icon}
      </span>
      <div className="min-w-0">
        <div className="text-xs font-medium uppercase tracking-wide text-ink-muted">{label}</div>
        <div className="font-display text-2xl font-semibold text-ink">{value}</div>
        {scope && <div className="text-xs text-ink-muted" data-testid="stat-scope">{scope}</div>}
        {sub && <div className="mt-0.5 text-xs text-ink-soft">{sub}</div>}
      </div>
    </div>
  );
}
