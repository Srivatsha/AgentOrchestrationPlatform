/**
 * File: triggerFormat.test.ts
 * Unit tests for the Triggers panel's pure helpers: the webhook URL/curl text, the cron shape
 * check, schedule wording, and relative times (including the Registry's habit of returning
 * last-fired timestamps without a trailing Z, which must still be read as UTC).
 */
import { describe, expect, it } from 'vitest';
import { SCHEDULE_PRESETS, cronShapeError, describeCron, relativeTime, webhookCurl, webhookUrl } from './triggerFormat';
import { MINIMAP_MIN_CANVAS_HEIGHT, TOOLS_MIN_CANVAS_HEIGHT, overlayVisibility } from '../../state/useElementHeight';

describe('webhook text', () => {
  it('builds the trigger endpoint URL without doubled slashes', () => {
    expect(webhookUrl('abc', 'http://registry.test/')).toBe('http://registry.test/api/v1/triggers/abc/webhook');
  });

  it('puts a placeholder, not a real secret, in curl unless the one-time secret is supplied', () => {
    expect(webhookCurl('abc', null, 'http://r')).toContain('<your secret>');
    expect(webhookCurl('abc', 's3cret', 'http://r')).toContain('X-Webhook-Secret: s3cret');
  });
});

describe('cron helpers', () => {
  it('requires five fields', () => {
    expect(cronShapeError('* * * *')).not.toBeNull();
    expect(cronShapeError('0 9 * * 1-5')).toBeNull();
    expect(cronShapeError('0 9 * * $')).not.toBeNull();
  });

  it('names a preset and otherwise echoes the expression', () => {
    expect(describeCron(SCHEDULE_PRESETS[0].cron)).toBe(SCHEDULE_PRESETS[0].label);
    expect(describeCron('7 7 7 7 *')).toBe('7 7 7 7 *');
    expect(describeCron(null)).toBe('Unknown schedule');
  });
});

describe('relativeTime', () => {
  const now = Date.parse('2026-11-03T10:00:00Z');
  it('says never when there is no timestamp', () => {
    expect(relativeTime(null, now)).toBe('never');
  });
  it('reads future and past', () => {
    expect(relativeTime('2026-11-03T10:05:00Z', now)).toBe('in 5 min');
    expect(relativeTime('2026-11-03T09:00:00Z', now)).toBe('1 h ago');
  });
  it('treats a timestamp with no zone as UTC', () => {
    expect(relativeTime('2026-11-03T09:55:00', now)).toBe('5 min ago');
  });
});

describe('overlayVisibility (the short-canvas fix)', () => {
  it('shows everything before the canvas is measured', () => {
    expect(overlayVisibility(null)).toEqual({ minimap: true, tools: true });
  });
  it('hides the minimap first, then the tools strip, as the canvas gets shorter', () => {
    expect(overlayVisibility(MINIMAP_MIN_CANVAS_HEIGHT)).toEqual({ minimap: true, tools: true });
    expect(overlayVisibility(MINIMAP_MIN_CANVAS_HEIGHT - 1)).toEqual({ minimap: false, tools: true });
    expect(overlayVisibility(TOOLS_MIN_CANVAS_HEIGHT - 1)).toEqual({ minimap: false, tools: false });
  });
});
