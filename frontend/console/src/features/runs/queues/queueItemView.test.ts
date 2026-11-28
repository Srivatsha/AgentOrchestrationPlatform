/**
 * File: queueItemView.test.ts
 * Added 2026-11-28 (build-queue-dispatch). Proves the display helpers of work queue items: the result summary, the result states, durations and run labels.
 */
import { describe, expect, it } from 'vitest';
import type { QueueItemSummary } from '@/shared/api/IQueueClient';
import { attemptOutcomeLabel, durationText, resultState, resultSummary, secondsBetween, shortRunLabel, sourceBadge, valueText } from './queueItemView';

/** Builds an item with the given overrides. */
function item(over: Partial<QueueItemSummary>): QueueItemSummary {
  return { itemId: 'i1', queueId: 'q1', statusName: 'Successful', priority: 0, reference: 'INV-1', retryCount: 0, createdAt: '2026-11-28T14:00:00Z', startedAt: null, endedAt: null, exceptionMessage: null, ...over };
}

describe('resultSummary and valueText', () => {
  it('joins key: value pairs and shortens long values and long results', () => {
    expect(resultSummary({ entryNumber: '4711', readBack: true })).toBe('entryNumber: 4711 · readBack: true');
    expect(resultSummary({ a: 1, b: 2, c: 3, d: 4, e: 5 })).toBe('a: 1 · b: 2 · c: 3 · d: 4 · …');
    expect(valueText('x'.repeat(60))).toBe(`${'x'.repeat(40)}…`);
    expect(valueText({ a: 1 })).toBe('{"a":1}');
    expect(resultSummary({})).toBeNull();
    expect(resultSummary(null)).toBeNull();
  });
});

describe('resultState', () => {
  it('shows a result summary for a successful item', () => {
    expect(resultState(item({ output: { outcome: 'Successful', result: { entryNumber: '4711' } } }))).toEqual({ kind: 'result', summary: 'entryNumber: 4711' });
  });

  it('shows the category, reason and message for a failed item', () => {
    const s = resultState(item({ statusName: 'Failed', category: 'Business', reasonCode: 'NO_PO', errorMessage: 'No PO', exceptionMessage: 'old' }));
    expect(s).toEqual({ kind: 'failed', category: 'Business', reasonCode: 'NO_PO', message: 'No PO' });
    expect(resultState(item({ statusName: 'Failed', exceptionMessage: 'boom' }))).toEqual({ kind: 'failed', category: null, reasonCode: null, message: 'boom' });
  });

  it('names the three no-result situations and a pending item', () => {
    expect(resultState(item({ output: { outcome: 'Successful' } })).kind).toBe('none');
    expect(resultState(item({ output: { resultError: 'RESULT_TOO_LARGE' } })).kind).toBe('too-large');
    expect(resultState(item({ output: { resultError: 'RESULT_INVALID' } })).kind).toBe('invalid');
    expect(resultState(item({ statusName: 'InProgress' })).kind).toBe('pending');
  });

  it('reads the top-level result of an older server shape', () => {
    expect(resultState(item({ result: { ok: true } }))).toEqual({ kind: 'result', summary: 'ok: true' });
  });
});

describe('durations, labels and badges', () => {
  it('writes durations in plain words', () => {
    expect(durationText(100)).toBe('1 min 40 s');
    expect(durationText(20)).toBe('20 s');
    expect(durationText(125)).toBe('2 min 05 s');
    expect(durationText(null)).toBe('—');
    expect(secondsBetween('2026-11-28T14:00:00Z', '2026-11-28T14:01:40Z')).toBe(100);
    expect(secondsBetween(null, 'x')).toBeNull();
  });

  it('labels runs, sources and attempt outcomes', () => {
    expect(shortRunLabel('7c1e0000-aaaa')).toBe('Run 7c1e…');
    expect(sourceBadge('workflow')).toBe('Added by a workflow');
    expect(sourceBadge('email')).toBe('Added from an email');
    expect(sourceBadge(undefined)).toBeNull();
    expect(attemptOutcomeLabel('Failed', 'System')).toBe('System error');
    expect(attemptOutcomeLabel('Failed', 'Business')).toBe('Business failure');
    expect(attemptOutcomeLabel('Successful', null)).toBe('Successful');
    expect(attemptOutcomeLabel(null, null)).toBe('In progress');
  });
});
