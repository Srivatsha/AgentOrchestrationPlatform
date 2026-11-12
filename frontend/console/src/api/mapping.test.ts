/**
 * File: mapping.test.ts
 * Proves the wire-DTO -> view-model mapping, including the "unknown status is an error, not a
 * blank badge" guarantee `parseRunStatus` makes, and the run-summary fields the Execution console shows.
 */
import { describe, expect, it } from 'vitest';
import { parseRunStatus, toRunSummary } from './mapping';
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

describe('toRunSummary - Execution fields', () => {
  it('carries workflow name, version number, project, trigger and the cancellation fact', () => {
    const summary = toRunSummary({
      runId: 'r1',
      status: 'Running',
      workflowVersionId: 'v1',
      startedAt: '2026-01-01T00:00:00Z',
      completedAt: null,
      outputPayloadJson: null,
      workflowName: 'Claims intake',
      workflowVersionNumber: 4,
      projectName: 'Claims',
      trigger: 'Manual',
      cancellationRequested: true,
      cancellationRequestedAt: '2026-01-01T00:01:00Z',
    });
    expect(summary).toMatchObject({ workflowName: 'Claims intake', workflowVersionNumber: 4, projectName: 'Claims', trigger: 'Manual', cancellationRequested: true });
    expect(summary.cancellationRequestedAt).toBeInstanceOf(Date);
  });

  it('defaults every optional field when the server omits it', () => {
    const summary = toRunSummary({ runId: 'r1', status: 'Queued', workflowVersionId: 'v1', startedAt: null, completedAt: null, outputPayloadJson: null });
    expect(summary).toMatchObject({ workflowName: null, workflowVersionNumber: null, trigger: null, cancellationRequested: false, workflowDeleted: false, outputWithheld: false });
    expect(toRunSummary({ runId: 'r1', status: 'Completed', workflowVersionId: 'v1', startedAt: null, completedAt: null, outputPayloadJson: null, outputWithheld: true }).outputWithheld).toBe(true);
    expect(summary.inputWithheld).toBe(false);
    expect(toRunSummary({ runId: 'r1', status: 'Completed', workflowVersionId: 'v1', startedAt: null, completedAt: null, outputPayloadJson: null, inputPayloadJson: null, inputWithheld: true }).inputWithheld).toBe(true);
  });
});
