/**
 * File: queueItemView.ts
 * Added 2026-11-28 (build-queue-dispatch). Pure display helpers for work queue items, shared by the Runs > Work queues list and the item detail: the Result column's
 * "key: value" summary, the result-state message (no result saved, too large, could not be stored), durations in plain words, short run ids and the source badge text.
 * Everything returns plain strings; callers render them as React text, never as HTML.
 */
import type { QueueFailureCategory, QueueItemSource, QueueItemSummary } from '@/shared/api/IQueueClient';

/** The most keys the list's Result cell shows before "…". */
export const RESULT_SUMMARY_KEYS = 4;

/** The longest text one value shows in a summary before it is cut. */
export const RESULT_VALUE_CHARS = 40;

/**
 * Turns one result or field value into short plain text.
 * @param value Any JSON value.
 * @returns Text: strings as they are, numbers and booleans as typed, null as "null", objects and lists as compact JSON; cut at 40 characters with an ellipsis.
 */
export function valueText(value: unknown): string {
  const text = typeof value === 'string' ? value : value === null || value === undefined ? 'null' : typeof value === 'object' ? JSON.stringify(value) : String(value);
  return text.length > RESULT_VALUE_CHARS ? `${text.slice(0, RESULT_VALUE_CHARS)}…` : text;
}

/**
 * Builds the "key: value · key: value" summary of a result.
 * @param result The item's result (a set of named fields), or null.
 * @returns The summary text, or null when there is no result or it has no keys.
 * @remarks Steps: take the first four keys in order; format each as `key: value` with the value cut short; join with " · "; add "…" when more keys exist.
 */
export function resultSummary(result: Record<string, unknown> | null | undefined): string | null {
  if (!result || typeof result !== 'object') return null;
  const keys = Object.keys(result);
  if (keys.length === 0) return null;
  const shown = keys.slice(0, RESULT_SUMMARY_KEYS).map((k) => `${k}: ${valueText(result[k])}`);
  return shown.join(' · ') + (keys.length > RESULT_SUMMARY_KEYS ? ' · …' : '');
}

/** What the Result column and the detail's Output say about an item's result. */
export type ResultState =
  | { readonly kind: 'result'; readonly summary: string }
  | { readonly kind: 'failed'; readonly category: QueueFailureCategory | null; readonly reasonCode: string | null; readonly message: string | null }
  | { readonly kind: 'none' }
  | { readonly kind: 'too-large' }
  | { readonly kind: 'invalid' }
  | { readonly kind: 'pending' };

/** The messages for the result states of the mockup. */
export const RESULT_STATE_MESSAGES = {
  none: 'No result saved: the performer’s End step has no result fields.',
  'too-large': 'Result too large to store: over 16 KB.',
  invalid: 'Result could not be stored: not a set of named fields.',
} as const;

/**
 * Decides what an item's Result cell shows.
 * @param item The item.
 * @returns The state: a failed item shows its category and reason (or its last error); a successful one its result summary, or why there is none; an item still waiting or running shows nothing yet.
 * @remarks Steps: a Failed item is `failed` with the latest attempt's category, reason code and message (the item's last error when no attempt recorded one); an item with a result is `result`; a resultError says too large or invalid; a Successful item with no result is `none`; anything else is `pending`.
 */
export function resultState(item: QueueItemSummary): ResultState {
  const output = item.output ?? null;
  if (item.statusName === 'Failed') {
    return { kind: 'failed', category: item.category ?? null, reasonCode: item.reasonCode ?? null, message: item.errorMessage ?? item.exceptionMessage ?? null };
  }
  const summary = resultSummary(output?.result ?? item.result ?? null);
  if (summary) return { kind: 'result', summary };
  if (output?.resultError === 'RESULT_TOO_LARGE') return { kind: 'too-large' };
  if (output?.resultError === 'RESULT_INVALID') return { kind: 'invalid' };
  if (item.statusName === 'Successful') return { kind: 'none' };
  return { kind: 'pending' };
}

/**
 * Writes a number of seconds in plain words.
 * @param seconds Whole seconds, or null.
 * @returns For example "1 min 40 s" or "20 s"; "—" for null.
 */
export function durationText(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined || !Number.isFinite(seconds) || seconds < 0) return '—';
  const total = Math.round(seconds);
  const minutes = Math.floor(total / 60);
  const rest = total % 60;
  return minutes > 0 ? `${minutes} min ${String(rest).padStart(2, '0')} s` : `${rest} s`;
}

/**
 * Seconds between two ISO timestamps.
 * @param from The start, or null.
 * @param to The end, or null.
 * @returns Whole seconds, or null when either is missing or not a date.
 */
export function secondsBetween(from: string | null | undefined, to: string | null | undefined): number | null {
  if (!from || !to) return null;
  const a = Date.parse(from);
  const b = Date.parse(to);
  return Number.isNaN(a) || Number.isNaN(b) ? null : Math.round((b - a) / 1000);
}

/**
 * Shortens a run id for a link label.
 * @param runId The run id.
 * @returns "Run " plus its first four characters and an ellipsis.
 */
export function shortRunLabel(runId: string): string {
  return `Run ${runId.slice(0, 4)}…`;
}

/** The badge text for the source an item came from. */
export function sourceBadge(source: QueueItemSource | null | undefined): string | null {
  if (source === 'workflow') return 'Added by a workflow';
  if (source === 'console') return 'Added in the Console';
  if (source === 'email') return 'Added from an email';
  return null;
}

/**
 * Turns an outcome of one attempt into the label the attempts table shows.
 * @param outcome The attempt's outcome.
 * @param category The attempt's failure category.
 * @returns "System error", "Business failure", "Cancelled", "Successful" or "In progress" when it has not ended.
 */
export function attemptOutcomeLabel(outcome: string | null | undefined, category: QueueFailureCategory | null | undefined): string {
  if (outcome === 'Successful') return 'Successful';
  if (outcome === 'Cancelled') return 'Cancelled';
  if (outcome === 'Failed') return category === 'Business' ? 'Business failure' : 'System error';
  return 'In progress';
}
