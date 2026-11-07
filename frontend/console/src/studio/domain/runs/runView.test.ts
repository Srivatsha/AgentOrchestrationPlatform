/**
 * File: runView.test.ts
 * Unit tests for the pure logic behind the live run view: what a timeline means for the canvas,
 * how durations and SLAs read, how often to poll, how run input is validated, and - the rule the
 * Run button hangs on - when there is something promoted to run.
 */
import { describe, expect, it } from 'vitest';
import type { PromotionOverview } from '../../api/versionsClient';
import {
  canCancelRun,
  canRerunRun,
  formatDuration,
  isFinalStatus,
  latestStepByNode,
  nextPollDelayMs,
  nodeVisuals,
  parseRunInput,
  resolveRunTarget,
  slaText,
  stepDurationMs,
  toVisual,
  type RunNodeStepDto,
  type RunTimelineDto,
} from './runView';

/**
 * Builds one per-node timeline step, a succeeded `toolkit.http` visit of node `a` unless overridden.
 * @param over Fields to override.
 * @returns A complete step DTO.
 */
const step = (over: Partial<RunNodeStepDto>): RunNodeStepDto => ({
  nodeId: 'a',
  nodeType: 'toolkit.http',
  visit: 1,
  state: 'Succeeded',
  startedAt: '2026-11-03T10:00:00Z',
  completedAt: '2026-11-03T10:00:02Z',
  summary: null,
  errorCategory: null,
  errorMessage: null,
  ...over,
});

/**
 * Builds a non-terminal, running timeline carrying the given steps, with history available.
 * @param nodes The per-node steps the timeline reports.
 * @returns A complete timeline DTO.
 */
const timeline = (nodes: RunNodeStepDto[]): RunTimelineDto => ({
  runId: 'r',
  status: 'Running',
  isTerminal: false,
  outcome: null,
  outcomeSummary: null,
  finalNodeId: null,
  startedAt: null,
  completedAt: null,
  nodes,
  approval: null,
  waitingUntilUtc: null,
  historyAvailable: true,
});

describe('node visuals', () => {
  it('maps every server state to a canvas visual', () => {
    expect(toVisual('Running')).toBe('running');
    expect(toVisual('Succeeded')).toBe('succeeded');
    expect(toVisual('Failed')).toBe('failed');
    expect(toVisual('WaitingOnApproval')).toBe('waiting-approval');
    expect(toVisual('Waiting')).toBe('waiting');
  });

  it('uses the latest visit of a node that a loop revisits', () => {
    const nodes = [step({ visit: 1, state: 'Failed' }), step({ visit: 2, state: 'Succeeded' }), step({ nodeId: 'b', state: 'Running' })];
    expect(latestStepByNode(nodes).get('a')?.visit).toBe(2);
    const visuals = nodeVisuals(timeline(nodes));
    expect(visuals.get('a')).toBe('succeeded');
    expect(visuals.get('b')).toBe('running');
  });

  it('gives nothing for nodes with no recorded execution, and for no timeline at all', () => {
    expect(nodeVisuals(null).size).toBe(0);
    expect(nodeVisuals(timeline([step({})])).has('never-ran')).toBe(false);
  });
});

describe('formatting', () => {
  it('formats durations at each scale', () => {
    expect(formatDuration(850)).toBe('850 ms');
    expect(formatDuration(4200)).toBe('4.2 s');
    expect(formatDuration(42_000)).toBe('42 s');
    expect(formatDuration(185_000)).toBe('3 min 5 s');
    expect(formatDuration(3_720_000)).toBe('1 h 02 min');
    expect(formatDuration(-1)).toBe('-');
  });

  it('measures a finished step and a still-running one against now', () => {
    expect(stepDurationMs(step({}), 0)).toBe(2000);
    expect(stepDurationMs(step({ completedAt: null }), Date.parse('2026-11-03T10:00:05Z'))).toBe(5000);
    expect(stepDurationMs(step({ startedAt: 'garbage' }), 0)).toBeNull();
  });

  it('words an SLA as due-in or overdue', () => {
    const now = Date.parse('2026-11-03T10:00:00Z');
    expect(slaText('2026-11-03T13:20:00Z', now)).toEqual({ text: 'due in 3 h 20 min', overdue: false });
    expect(slaText('2026-11-03T09:55:00Z', now)).toEqual({ text: 'overdue by 5 min', overdue: true });
    expect(slaText('nope', now).overdue).toBe(false);
  });
});

describe('polling cadence', () => {
  it('is quick for a young run and backs off for an old one', () => {
    expect(nextPollDelayMs(0)).toBe(1500);
    expect(nextPollDelayMs(29_000)).toBe(1500);
    expect(nextPollDelayMs(60_000)).toBe(3000);
    expect(nextPollDelayMs(600_000)).toBe(6000);
    expect(nextPollDelayMs(Number.NaN)).toBe(1500);
  });
});

describe('run input', () => {
  it('treats blank as an empty object', () => {
    expect(parseRunInput('   ')).toEqual({ ok: true, json: '{}' });
  });
  it('accepts valid JSON and trims it', () => {
    expect(parseRunInput(' {"a": 1} ')).toEqual({ ok: true, json: '{"a": 1}' });
  });
  it('rejects invalid JSON with a message', () => {
    const r = parseRunInput('{"a": ');
    expect(r.ok).toBe(false);
    if (!r.ok) expect(r.error).toMatch(/valid JSON/);
  });
});

describe('resolveRunTarget', () => {
  const overview = (devVersion: number | null): PromotionOverview => ({
    environments: [
      { environment: 'Dev', versionId: devVersion === null ? null : 'v', versionNumber: devVersion, promotedAtUtc: null, requiresSeparateApprover: false },
      { environment: 'Prod', versionId: 'p', versionNumber: 9, promotedAtUtc: null, requiresSeparateApprover: false },
    ],
    history: [],
  });

  it('can run the version promoted to Dev', () => {
    expect(resolveRunTarget(overview(3))).toEqual({ canRun: true, versionNumber: 3 });
  });

  it('refuses when only another environment has a promotion, and points at Promote', () => {
    const r = resolveRunTarget(overview(null));
    expect(r.canRun).toBe(false);
    if (!r.canRun) expect(r.reason).toMatch(/Promote/);
  });

  it('refuses when the overview is unknown', () => {
    expect(resolveRunTarget(null).canRun).toBe(false);
  });
});

describe('run actions follow the state machine', () => {
  it('treats Completed, Failed and Cancelled as final and nothing else', () => {
    for (const s of ['Completed', 'Failed', 'Cancelled']) expect(isFinalStatus(s)).toBe(true);
    for (const s of ['Queued', 'Dispatched', 'Running', 'Paused', 'Retrying']) expect(isFinalStatus(s)).toBe(false);
  });

  it('offers Cancel on every live status, but not once final or once a cancel is already requested', () => {
    for (const s of ['Queued', 'Dispatched', 'Running', 'Paused', 'Retrying']) expect(canCancelRun(s, false)).toBe(true);
    expect(canCancelRun('Running', true)).toBe(false);
    expect(canCancelRun('Completed', false)).toBe(false);
    expect(canCancelRun('Cancelled', false)).toBe(false);
  });

  it('offers Run again only after the run has ended', () => {
    expect(canRerunRun('Failed')).toBe(true);
    expect(canRerunRun('Cancelled')).toBe(true);
    expect(canRerunRun('Running')).toBe(false);
    expect(canRerunRun('Paused')).toBe(false);
  });
});
