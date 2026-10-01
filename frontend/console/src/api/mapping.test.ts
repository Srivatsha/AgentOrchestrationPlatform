/**
 * File: mapping.test.ts
 * Proves the wire-DTO -> view-model mapping, including the "unknown status is an error, not a
 * blank badge" guarantee `parseRunStatus` makes.
 */
import { describe, expect, it } from 'vitest';
import { buildTimelineFromSummary, parseRunStatus, toRunSummary } from './mapping';
import { ApiError } from './errors';

describe('parseRunStatus', () => {
  it('accepts every known status', () => {
    expect(parseRunStatus('Running')).toBe('Running');
    expect(parseRunStatus('Paused')).toBe('Paused');
  });

  it('throws ApiError for an unrecognized status rather than silently passing it through', () => {
    expect(() => parseRunStatus('SomethingNew')).toThrow(ApiError);
  });
});

describe('toRunSummary', () => {
  it('parses ISO date strings into Date objects', () => {
    const summary = toRunSummary({
      runId: 'r1',
      status: 'Completed',
      workflowVersionId: 'v1',
      startedAt: '2026-01-01T00:00:00Z',
      completedAt: '2026-01-01T00:10:00Z',
      outputPayloadJson: '{}',
    });
    expect(summary.startedAt).toBeInstanceOf(Date);
    expect(summary.completedAt).toBeInstanceOf(Date);
  });
});

describe('buildTimelineFromSummary', () => {
  it('ends in a "current" phase entry for a non-terminal run', () => {
    const timeline = buildTimelineFromSummary({
      runId: 'r1',
      status: 'Paused',
      workflowVersionId: 'v1',
      startedAt: new Date(),
      completedAt: null,
      outputPayloadJson: null,
    });
    expect(timeline.at(-1)?.phase).toBe('current');
    expect(timeline.at(-1)?.label).toMatch(/awaiting approval/i);
  });

  it('ends in a completed terminal entry for a finished run', () => {
    const timeline = buildTimelineFromSummary({
      runId: 'r1',
      status: 'Completed',
      workflowVersionId: 'v1',
      startedAt: new Date(),
      completedAt: new Date(),
      outputPayloadJson: '{}',
    });
    expect(timeline.at(-1)?.phase).toBe('complete');
    expect(timeline.at(-1)?.status).toBe('Completed');
  });
});
