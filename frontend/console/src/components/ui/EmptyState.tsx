/**
 * File: EmptyState.tsx
 * The shared "nothing here yet" block for lists and panels: optional icon, a title that says
 * what is empty, a sentence on why or what to do, and an optional action. One component so every
 * empty list reads the same.
 */
import type { ReactNode } from 'react';

/**
 * Renders an empty-state block.
 * @param title What is empty, e.g. "No queues yet".
 * @param description Optional guidance: why it is empty or how to fill it.
 * @param icon Optional icon element (decorative, hidden from assistive tech).
 * @param action Optional call to action, usually a `Button`.
 * @param className Extra layout classes.
 */
export function EmptyState({
  title,
  description,
  icon,
  action,
  className = '',
}: {
  title: string;
  description?: ReactNode;
  icon?: ReactNode;
  action?: ReactNode;
  className?: string;
}) {
  return (
    <div className={`flex flex-col items-center gap-2 rounded-lg border border-dashed border-border px-6 py-10 text-center ${className}`}>
      {icon && (
        <span className="text-ink-muted" aria-hidden="true">
          {icon}
        </span>
      )}
      <h3 className="font-display text-base font-semibold text-ink">{title}</h3>
      {description && <p className="max-w-md text-sm text-ink-soft">{description}</p>}
      {action && <div className="mt-2">{action}</div>}
    </div>
  );
}
