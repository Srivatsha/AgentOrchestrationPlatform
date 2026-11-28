// File: loopProgress.test.ts
// Proves the run page's loop progress from a timeline: rows begun, done and failed, the "Row n of m" sentence once the
// total is known and without "of m" before, the per-step pills, and no entry for a loop whose body has not started.

import { describe, expect, it } from 'vitest';
import { edge, node, rowsLoopGraph } from '../loops/loopFixtures';
import { deriveLoopProgress } from './loopProgress';
import type { RunNodeStepDto, RunTimelineDto } from './runView';

/** One timeline step. */
function step(nodeId: string, visit: number, state: RunNodeStepDto['state']): RunNodeStepDto {
  return { nodeId, nodeType: 'tool.run', visit, state, startedAt: `2026-11-28T10:0${visit}:00Z`, completedAt: state === 'Running' ? null : `2026-11-28T10:0${visit}:30Z`, summary: null, errorCategory: null, errorMessage: null };
}

/** A timeline with the given steps. */
function timeline(nodes: RunNodeStepDto[], over: Partial<RunTimelineDto> = {}): RunTimelineDto {
  return { runId: 'r1', status: 'Running', isTerminal: false, outcome: null, outcomeSummary: null, finalNodeId: null, startedAt: null, completedAt: null, nodes, approval: null, waitingUntilUtc: null, historyAvailable: true, ...over };
}

describe('deriveLoopProgress', () => {
  it('has no entry before the body starts, or without a timeline', () => {
    expect(deriveLoopProgress(rowsLoopGraph(), null).size).toBe(0);
    expect(deriveLoopProgress(rowsLoopGraph(), timeline([step('read', 1, 'Succeeded')])).size).toBe(0);
  });

  it('counts rows done and the row in flight, without a total while the loop is going', () => {
    const steps = [1, 2, 3].flatMap((v) => [step('a', v, 'Succeeded'), step('b', v, 'Succeeded')]).concat([step('a', 4, 'Running')]);
    const progress = deriveLoopProgress(rowsLoopGraph(), timeline(steps)).get('loop')!;
    expect(progress).toMatchObject({ done: 3, failed: 0, current: 4, total: null });
    expect(progress.text).toBe('Row 4, 3 done, 0 failed');
    expect(progress.stepPills.get('a')).toBe('3 done');
  });

  it('knows the total once the loop is over and writes "Row n of m, x done, y failed"', () => {
    const steps = [1, 2, 3].flatMap((v) => [step('a', v, v === 2 ? 'Failed' : 'Succeeded'), ...(v === 2 ? [] : [step('b', v, 'Succeeded')])]);
    const progress = deriveLoopProgress(rowsLoopGraph(), timeline(steps, { isTerminal: true, status: 'Completed' })).get('loop')!;
    expect(progress).toMatchObject({ done: 2, failed: 1, total: 3 });
    expect(progress.text).toBe('Row 3 of 3, 2 done, 1 failed');
    expect(progress.stepPills.get('a')).toBe('2 of 3 done');
    expect(progress.stepPills.get('b')).toBe('2 of 3 done');
  });

  it('knows the total when a step after the loop has started', () => {
    const steps = [1, 2].flatMap((v) => [step('a', v, 'Succeeded'), step('b', v, 'Succeeded')]).concat([step('end', 1, 'Running')]);
    expect(deriveLoopProgress(rowsLoopGraph(), timeline(steps)).get('loop')!.total).toBe(2);
  });

  it('does not claim a total while a body step is still open', () => {
    const steps = [step('a', 1, 'Succeeded'), step('b', 1, 'Running')];
    expect(deriveLoopProgress(rowsLoopGraph(), timeline(steps, { isTerminal: true })).get('loop')!.total).toBeNull();
  });

  it('tracks each loop on its own', () => {
    const graph = rowsLoopGraph();
    const two = { ...graph, nodes: [...graph.nodes, node('loop2', 'loop.foreach'), node('c')], edges: [...graph.edges, edge('end', 'loop2'), edge('loop2', 'c', 'OnSuccess'), edge('c', 'loop2', 'OnSuccess')] };
    const progress = deriveLoopProgress(two, timeline([step('a', 1, 'Succeeded'), step('b', 1, 'Succeeded')]));
    expect([...progress.keys()]).toEqual(['loop']);
  });
});
