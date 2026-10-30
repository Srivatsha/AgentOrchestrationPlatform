/**
 * File: StatTile.tsx
 * One labeled metric card -- the Dashboard's landing-page summary cards. A plain, reusable
 * presentational component: it knows nothing about where its number comes from, so every one of
 * the five Dashboard metric families (runs/approvals/queues/cost/agent activity) renders through
 * the same component rather than five bespoke card layouts.
 */
import type { ReactNode } from 'react';

export function StatTile({
  label,
  value,
  sub,
  icon,
  tone = 'default',
}: {
  label: string;
  value: ReactNode;
  sub?: ReactNode;
  icon: ReactNode;
  tone?: 'default' | 'success' | 'warning' | 'danger';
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
        {sub && <div className="mt-0.5 text-xs text-ink-soft">{sub}</div>}
      </div>
    </div>
  );
}
