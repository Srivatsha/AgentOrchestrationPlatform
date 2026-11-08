/**
 * File: Alert.tsx
 * An inline message banner (info, success, warning, danger) on the status tokens. Danger and
 * warning use `role="alert"` so assistive tech announces them at once; info and success use
 * `role="status"` (polite). Colour is never the only signal: each tone has a leading icon and
 * the optional title names the problem in words.
 */
import type { ReactNode } from 'react';
import { IconActivity, IconCheck, IconClock, IconX } from '../icons';
import { Button } from './Button';

/** The four tones, mapped to the semantic status tokens. */
export type AlertTone = 'info' | 'success' | 'warning' | 'danger';

const TONE_CLASSES: Record<AlertTone, string> = {
  info: 'border-accent bg-accent-tint',
  success: 'border-success bg-success-tint',
  warning: 'border-warning bg-warning-tint',
  danger: 'border-danger bg-danger-tint',
};

const ICON_CLASSES: Record<AlertTone, string> = {
  info: 'text-accent',
  success: 'text-success',
  warning: 'text-warning',
  danger: 'text-danger',
};

/** Picks the leading icon for a tone. */
function ToneIcon({ tone }: { tone: AlertTone }) {
  if (tone === 'success') return <IconCheck size={16} />;
  if (tone === 'warning') return <IconClock size={16} />;
  if (tone === 'danger') return <IconX size={16} />;
  return <IconActivity size={16} />;
}

/**
 * Renders an inline alert.
 * @param tone The tone; defaults to `info`.
 * @param title Optional bold first line.
 * @param children The message body.
 * @param onDismiss When given, shows a Dismiss button that calls it.
 * @param className Extra layout classes (margins), never colours.
 */
export function Alert({
  tone = 'info',
  title,
  children,
  onDismiss,
  className = '',
}: {
  tone?: AlertTone;
  title?: string;
  children?: ReactNode;
  onDismiss?(): void;
  className?: string;
}) {
  return (
    <div
      role={tone === 'danger' || tone === 'warning' ? 'alert' : 'status'}
      className={`flex items-start gap-2.5 rounded-md border px-3 py-2.5 text-sm text-ink ${TONE_CLASSES[tone]} ${className}`}
    >
      <span className={`mt-0.5 flex-none ${ICON_CLASSES[tone]}`} aria-hidden="true">
        <ToneIcon tone={tone} />
      </span>
      <div className="min-w-0 flex-1">
        {title && <div className="font-semibold">{title}</div>}
        {children && <div className={title ? 'text-ink-soft' : ''}>{children}</div>}
      </div>
      {onDismiss && (
        <Button variant="ghost" size="icon-sm" aria-label="Dismiss" onClick={onDismiss}>
          <IconX size={14} />
        </Button>
      )}
    </div>
  );
}
