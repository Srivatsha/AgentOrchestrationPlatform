/**
 * File: StatusLine.tsx
 * Added 2026-11-20 (build-console-polish). The ONE status line of an object (an agent, a tool, a connection): a single slim
 * sentence such as "Published v1 · your changes become v2 when you save" or "Draft v2 · waiting for approval by someone else",
 * on the status tokens. It replaces the several lines of version talk the editors used to scatter over the page. Colour is never
 * the only signal: the tone has a leading icon and the sentence says the state in words. It is a polite live region, so a change
 * (saved, waiting for approval) is announced without stealing focus.
 */
import type { ReactNode } from 'react';
import { IconActivity, IconCheck, IconClock, IconX } from './icons';

/** The tones of a status line, mapped to the semantic status tokens. `neutral` is for archived or read-only. */
export type StatusLineTone = 'neutral' | 'info' | 'success' | 'warning' | 'danger';

const TONE_CLASSES: Record<StatusLineTone, string> = {
  neutral: 'border-control-border bg-surface-2',
  info: 'border-info bg-info-tint',
  success: 'border-success bg-success-tint',
  warning: 'border-warning bg-warning-tint',
  danger: 'border-danger bg-danger-tint',
};

const ICON_CLASSES: Record<StatusLineTone, string> = {
  neutral: 'text-ink-soft',
  info: 'text-info',
  success: 'text-success',
  warning: 'text-warning',
  danger: 'text-danger',
};

/** Picks the leading icon of a tone. */
function ToneIcon({ tone }: { tone: StatusLineTone }) {
  if (tone === 'success') return <IconCheck size={16} />;
  if (tone === 'warning') return <IconClock size={16} />;
  if (tone === 'danger') return <IconX size={16} />;
  return <IconActivity size={16} />;
}

/**
 * Renders the status line.
 * @param props `tone` (default neutral), `children` the sentence, `id` an optional element id (so a control can point at it with aria-describedby), `className` extra layout classes.
 * @returns A bordered one-line region with `role="status"`.
 */
export function StatusLine({ tone = 'neutral', children, id, className = '' }: { tone?: StatusLineTone; children: ReactNode; id?: string; className?: string }) {
  return (
    <div id={id} role="status" data-tone={tone} className={`flex items-center gap-2 rounded-md border-l-4 px-3 py-2 text-sm text-ink ${TONE_CLASSES[tone]} ${className}`}>
      <span aria-hidden="true" className={`flex-none ${ICON_CLASSES[tone]}`}>
        <ToneIcon tone={tone} />
      </span>
      <span>{children}</span>
    </div>
  );
}
