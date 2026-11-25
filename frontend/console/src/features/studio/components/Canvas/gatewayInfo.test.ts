// File: gatewayInfo.test.ts
// Proves the fork/join/for-each rules: which edges fan out or in, and the join's "waits for all N" and
// "k of N finished" captions.

import { describe, expect, it } from 'vitest';
import type { RunNodeOverlay } from '../../domain/runs/runOverlay';
import type { WorkflowGraph } from '../../domain/types';
import { fanOf, isParallelGateway, joinCaption } from './gatewayInfo';

const graph = {
  startNodeId: 'f',
  nodes: [],
  edges: [
    { edgeId: 'e1', fromNodeId: 'f', toNodeId: 'a', conditionType: 'Always' },
    { edgeId: 'e2', fromNodeId: 'f', toNodeId: 'b', conditionType: 'Always' },
    { edgeId: 'e3', fromNodeId: 'f', toNodeId: 'c', conditionType: 'Always' },
    { edgeId: 'e4', fromNodeId: 'a', toNodeId: 'j', conditionType: 'Always' },
    { edgeId: 'e5', fromNodeId: 'b', toNodeId: 'j', conditionType: 'Always' },
    { edgeId: 'e6', fromNodeId: 'c', toNodeId: 'j', conditionType: 'Always' },
  ],
} as unknown as WorkflowGraph;

describe('fanOf', () => {
  it('fork branches and the for-each body fan out; an OnFailure edge does not', () => {
    expect(fanOf('parallel.fork', 'a', 'Always')).toBe('out');
    expect(fanOf('loop.foreach', 'body', 'OnSuccess')).toBe('out');
    expect(fanOf('parallel.fork', 'a', 'OnFailure')).toBeUndefined();
  });

  it('every edge into a join fans in; ordinary edges are not fans', () => {
    expect(fanOf('tool.run', 'parallel.join', 'Always')).toBe('in');
    expect(fanOf('tool.run', 'decision', 'Always')).toBeUndefined();
  });
});

describe('isParallelGateway', () => {
  it('is true for fork and join only', () => {
    expect(isParallelGateway('parallel.fork')).toBe(true);
    expect(isParallelGateway('parallel.join')).toBe(true);
    expect(isParallelGateway('decision')).toBe(false);
    expect(isParallelGateway(undefined)).toBe(false);
  });
});

describe('joinCaption', () => {
  it('says how many branches the join waits for, with no progress in Studio', () => {
    expect(joinCaption(graph, 'j', undefined)).toEqual({ waits: 'waits for all 3' });
  });

  it('counts finished branches from the run overlay', () => {
    const overlay = new Map<string, RunNodeOverlay>([
      ['a', 'done'],
      ['b', 'running'],
      ['c', 'done'],
    ]);
    expect(joinCaption(graph, 'j', overlay)).toEqual({ waits: 'waits for all 3', progress: '2 of 3 finished' });
    expect(joinCaption(graph, 'j', new Map()).progress).toBe('0 of 3 finished');
  });
});
