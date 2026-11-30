/**
 * File: weekWindow.test.ts
 * Tests for the week boundary and the duration wording of the Approvals summary: the week starts on Monday 00:00 in the user's own time zone
 * (checked in Auckland, Los Angeles and across a daylight-saving change), the instant itself belongs to the new week, and durations read as "2 h 10 min".
 */
import { afterEach, describe, expect, it } from 'vitest';
import { formatDecisionTime, startOfWeekLocal } from './weekWindow';

const originalTz = process.env.TZ;

afterEach(() => {
  if (originalTz === undefined) delete process.env.TZ;
  else process.env.TZ = originalTz;
});

describe('startOfWeekLocal', () => {
  it('finds Monday 00:00 local for a Wednesday, a Sunday night and a Monday', () => {
    process.env.TZ = 'UTC';
    expect(startOfWeekLocal(new Date('2026-11-25T12:00:00Z')).toISOString()).toBe('2026-11-23T00:00:00.000Z');
    expect(startOfWeekLocal(new Date('2026-11-29T23:59:59Z')).toISOString()).toBe('2026-11-23T00:00:00.000Z');
    expect(startOfWeekLocal(new Date('2026-11-23T00:00:00Z')).toISOString()).toBe('2026-11-23T00:00:00.000Z');
    expect(startOfWeekLocal(new Date('2026-11-22T23:59:59Z')).toISOString()).toBe('2026-11-16T00:00:00.000Z');
  });

  it('follows the user time zone: the same instant is in different weeks in Auckland and Los Angeles', () => {
    const instant = new Date('2026-11-29T20:00:00Z');
    process.env.TZ = 'Pacific/Auckland'; // UTC+13: already Monday 30 Nov 09:00
    expect(startOfWeekLocal(instant).toISOString()).toBe('2026-11-29T11:00:00.000Z');
    process.env.TZ = 'America/Los_Angeles'; // UTC-8: still Sunday 29 Nov 12:00
    expect(startOfWeekLocal(instant).toISOString()).toBe('2026-11-23T08:00:00.000Z');
  });

  it('uses local midnight, not 7 x 24 hours, across a daylight-saving change', () => {
    process.env.TZ = 'America/Los_Angeles'; // clocks went back on Sunday 1 Nov 2026
    expect(startOfWeekLocal(new Date('2026-11-04T18:00:00Z')).toISOString()).toBe('2026-11-02T08:00:00.000Z'); // Monday 2 Nov 00:00 PST
    expect(startOfWeekLocal(new Date('2026-10-30T18:00:00Z')).toISOString()).toBe('2026-10-26T07:00:00.000Z'); // Monday 26 Oct 00:00 PDT
  });
});

describe('formatDecisionTime', () => {
  it('words durations and the empty case', () => {
    expect(formatDecisionTime(null)).toBe('no decisions yet');
    expect(formatDecisionTime(30)).toBe('under 1 min');
    expect(formatDecisionTime(45 * 60)).toBe('45 min');
    expect(formatDecisionTime(2 * 3600 + 10 * 60)).toBe('2 h 10 min');
    expect(formatDecisionTime(2 * 3600)).toBe('2 h');
    expect(formatDecisionTime(2 * 3600 + 10 * 60 + 29)).toBe('2 h 10 min');
  });
});
