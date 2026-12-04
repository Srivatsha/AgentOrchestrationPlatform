/**
 * File: StepChip.tsx
 * The small status pill of the Steps tab (outcome, Refused, Not saved, issue severity). Colours come only from the status
 * design tokens (`*-tint` and the matching text colour), so a theme change is one edit of the token file. Text is always shown, never colour alone.
 */
import type { ChipTone } from './stepFormat';

/** Token classes per tone. */
const TONE: Readonly<Record<ChipTone, string>> = {
  success: 'bg-success-tint text-success',
  danger: 'bg-danger-tint text-danger',
  warning: 'bg-warning-tint text-warning',
  info: 'bg-info-tint text-info',
  neutral: 'bg-surface-2 text-ink-soft',
};

/**
 * A rounded pill.
 * @param props The words and the tone.
 * @returns The chip with `data-tone` for tests.
 */
export function StepChip({ label, tone, title }: { label: string; tone: ChipTone; title?: string }) {
  return (
    <span data-tone={tone} title={title} className={`inline-flex items-center rounded-full px-2 py-0.5 text-xs font-semibold ${TONE[tone]}`}>
      {label}
    </span>
  );
}
