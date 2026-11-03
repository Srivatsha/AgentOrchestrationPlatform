/**
 * File: versionFormat.test.ts
 * Pins the UTC-parsing rule that keeps version timestamps from showing hours off.
 */
import { describe, expect, it } from 'vitest';
import { authorLabel, parseUtc } from './versionFormat';

describe('parseUtc', () => {
  it('treats a zone-less Registry timestamp as UTC', () => {
    expect(parseUtc('2026-11-01T10:00:00').toISOString()).toBe('2026-11-01T10:00:00.000Z');
    expect(parseUtc('2026-11-01T10:00:00.1234567').getUTCHours()).toBe(10);
  });

  it('leaves timestamps that already carry a zone alone', () => {
    expect(parseUtc('2026-11-01T10:00:00Z').toISOString()).toBe('2026-11-01T10:00:00.000Z');
    expect(parseUtc('2026-11-01T12:00:00+02:00').toISOString()).toBe('2026-11-01T10:00:00.000Z');
  });
});

describe('authorLabel', () => {
  it('prefers the display name and otherwise falls back to a short id prefix', () => {
    expect(authorLabel('Dev User', '22222222-2222-2222-2222-222222222222')).toBe('Dev User');
    expect(authorLabel(null, '22222222-2222-2222-2222-222222222222')).toBe('user 22222222');
    expect(authorLabel('  ', 'abcdef12-0000')).toBe('user abcdef12');
  });
});
