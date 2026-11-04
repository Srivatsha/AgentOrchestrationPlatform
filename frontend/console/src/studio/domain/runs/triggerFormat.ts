// File: triggerFormat.ts
// Pure helpers for the Triggers panel: the webhook URL to show, schedule presets, a light shape
// check for a cron expression, and how to word a trigger's timing. The Registry is the authority on
// whether a cron expression is valid (it parses with Cronos and answers 400); the check here only
// catches the obvious typo before a round trip.

import { WORKFLOW_REGISTRY_BASE_URL } from '../../api/config';

/** The URL a caller POSTs to in order to fire a webhook trigger. */
export function webhookUrl(triggerId: string, baseUrl: string = WORKFLOW_REGISTRY_BASE_URL): string {
  return `${baseUrl.replace(/\/+$/, '')}/api/v1/triggers/${encodeURIComponent(triggerId)}/webhook`;
}

/** A ready-to-paste curl example. The secret is a placeholder unless the caller has the one-time value. */
export function webhookCurl(triggerId: string, secret: string | null, baseUrl?: string): string {
  return `curl -X POST "${webhookUrl(triggerId, baseUrl)}" -H "X-Webhook-Secret: ${secret ?? '<your secret>'}" -H "X-Idempotency-Key: <unique per event>"`;
}

/** Schedule presets (cron is evaluated in UTC). */
export const SCHEDULE_PRESETS: ReadonlyArray<{ readonly label: string; readonly cron: string }> = [
  { label: 'Every minute', cron: '* * * * *' },
  { label: 'Every 5 minutes', cron: '*/5 * * * *' },
  { label: 'Every hour', cron: '0 * * * *' },
  { label: 'Every day at 09:00 UTC', cron: '0 9 * * *' },
  { label: 'Weekdays at 09:00 UTC', cron: '0 9 * * 1-5' },
];

/** Returns an error message if `expr` is clearly not a 5-field cron expression, else null. */
export function cronShapeError(expr: string): string | null {
  const parts = expr.trim().split(/\s+/).filter(Boolean);
  if (parts.length !== 5) return 'Use 5 fields: minute hour day-of-month month day-of-week (for example "0 9 * * 1-5").';
  if (!parts.every((p) => /^[0-9*/,\-A-Za-z?LW#]+$/.test(p))) return 'A field contains a character cron does not allow.';
  return null;
}

/** Friendly label for a cron expression: the preset name if it matches one, else the expression itself. */
export function describeCron(expr: string | null): string {
  if (!expr) return 'Unknown schedule';
  return SCHEDULE_PRESETS.find((p) => p.cron === expr.trim())?.label ?? expr;
}

/** "in 3 min" / "2 h ago" style relative time against `nowMs`; the exact UTC instant belongs in a tooltip. */
export function relativeTime(iso: string | null, nowMs: number): string {
  if (!iso) return 'never';
  const t = Date.parse(iso.endsWith('Z') || /[+-]\d\d:\d\d$/.test(iso) ? iso : `${iso}Z`);
  if (Number.isNaN(t)) return 'unknown';
  const delta = t - nowMs;
  const abs = Math.abs(delta);
  const minutes = Math.round(abs / 60_000);
  const span = abs < 60_000 ? 'less than a minute' : minutes < 60 ? `${minutes} min` : minutes < 48 * 60 ? `${Math.round(minutes / 60)} h` : `${Math.round(minutes / 1440)} days`;
  return delta >= 0 ? `in ${span}` : `${span} ago`;
}
