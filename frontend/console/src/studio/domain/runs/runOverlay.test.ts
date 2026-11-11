// File: runOverlay.test.ts
// Proves the run overlay maps every run status and node outcome to one of the eight drawn states, and that
// taken edges (including a loop-back) are worked out from the timeline alone.

import { describe, expect, it } from 'vitest';
import { makeStep, makeTimeline, VIZ_GRAPH } from '../../../test/runFixtures';
import { RUN_OVERLAY_HINT, RUN_OVERLAY_LABEL, RUN_OVERLAY_ORDER, deriveRunOverlay } from './runOverlay';

describe('deriveRunOverlay: node states', () => {
  it('draws every node as not reached before the run has any step', () => {
    const o = deriveRunOverlay(VIZ_GRAPH, makeTimeline(), 'Queued');
    expect([...o.nodes.values()]).toEqual(Array(5).fill('not-reached'));
    expect(o.takenEdgeIds.size).toBe(0);
  });

  it('draws every node as not reached when the timeline has not loaded', () => {
    const o = deriveRunOverlay(VIZ_GRAPH, null, 'Queued');
    expect(o.nodes.get('intake')).toBe('not-reached');
  });

  it('maps Succeeded to done, Running to running and an open approval to waiting-approval', () => {
    const timeline = makeTimeline({ nodes: [makeStep('intake', 'Succeeded', 0), makeStep('check', 'Succeeded', 1), makeStep('approve', 'WaitingOnApproval', 2)] });
    const o = deriveRunOverlay(VIZ_GRAPH, timeline, 'Paused');
    expect(o.nodes.get('intake')).toBe('done');
    expect(o.nodes.get('check')).toBe('done');
    expect(o.nodes.get('approve')).toBe('waiting-approval');
    expect(o.nodes.get('done')).toBe('not-reached');
    const running = deriveRunOverlay(VIZ_GRAPH, makeTimeline({ nodes: [makeStep('intake', 'Running', 0)] }), 'Running');
    expect(running.nodes.get('intake')).toBe('running');
  });

  it('maps a failed step to failed', () => {
    const o = deriveRunOverlay(VIZ_GRAPH, makeTimeline({ isTerminal: true, nodes: [makeStep('intake', 'Failed', 0)] }), 'Failed');
    expect(o.nodes.get('intake')).toBe('failed');
  });

  it('maps a non-approval wait to waiting-timer', () => {
    const o = deriveRunOverlay(VIZ_GRAPH, makeTimeline({ nodes: [makeStep('intake', 'Waiting', 0)] }), 'Running');
    expect(o.nodes.get('intake')).toBe('waiting-timer');
  });

  it('shows the latest failed step of a Retrying run as retrying, and only that step', () => {
    const timeline = makeTimeline({ nodes: [makeStep('intake', 'Failed', 0), makeStep('check', 'Succeeded', 1), makeStep('fix', 'Failed', 2)] });
    const o = deriveRunOverlay(VIZ_GRAPH, timeline, 'Retrying');
    expect(o.nodes.get('fix')).toBe('retrying');
    expect(o.nodes.get('intake')).toBe('failed');
  });

  it('turns steps still open when the run ended Cancelled into cancelled, and leaves finished ones done', () => {
    const timeline = makeTimeline({ isTerminal: true, outcome: 'Cancelled', nodes: [makeStep('intake', 'Succeeded', 0), makeStep('approve', 'WaitingOnApproval', 1)] });
    const o = deriveRunOverlay(VIZ_GRAPH, timeline, 'Cancelled');
    expect(o.nodes.get('approve')).toBe('cancelled');
    expect(o.nodes.get('intake')).toBe('done');
    const running = deriveRunOverlay(VIZ_GRAPH, makeTimeline({ nodes: [makeStep('intake', 'Running', 0)] }), 'Cancelled');
    expect(running.nodes.get('intake')).toBe('cancelled');
  });

  it('uses the latest visit of a node a loop ran twice', () => {
    const timeline = makeTimeline({ nodes: [makeStep('check', 'Failed', 1), makeStep('fix', 'Succeeded', 2), makeStep('check', 'Succeeded', 3, { visit: 2 })] });
    expect(deriveRunOverlay(VIZ_GRAPH, timeline, 'Running').nodes.get('check')).toBe('done');
  });

  it('shows an unvisited wait.timer after the last finished step as waiting-timer while the run sleeps', () => {
    const graph = {
      startNodeId: 'a',
      nodes: [
        { nodeId: 'a', nodeType: 'toolkit.http', properties: {} },
        { nodeId: 'nap', nodeType: 'wait.timer', properties: {} },
      ],
      edges: [{ edgeId: 'e', fromNodeId: 'a', toNodeId: 'nap', conditionType: 'Always' as const }],
    };
    const timeline = makeTimeline({ nodes: [makeStep('a', 'Succeeded', 0)], waitingUntilUtc: new Date(Date.now() + 60000).toISOString() });
    const o = deriveRunOverlay(graph, timeline, 'Running');
    expect(o.nodes.get('nap')).toBe('waiting-timer');
    expect(o.takenEdgeIds.has('e')).toBe(true);
  });

  it('gives every node an entry and uses only the eight known states', () => {
    const timeline = makeTimeline({ nodes: [makeStep('intake', 'Succeeded', 0), makeStep('check', 'Failed', 1)] });
    const o = deriveRunOverlay(VIZ_GRAPH, timeline, 'Running');
    expect(o.nodes.size).toBe(VIZ_GRAPH.nodes.length);
    for (const state of o.nodes.values()) expect(RUN_OVERLAY_ORDER).toContain(state);
  });
});

describe('deriveRunOverlay: taken edges', () => {
  it('marks the branch the run took and leaves the other untouched', () => {
    const timeline = makeTimeline({ nodes: [makeStep('intake', 'Succeeded', 0), makeStep('check', 'Succeeded', 1), makeStep('approve', 'WaitingOnApproval', 2)] });
    const taken = deriveRunOverlay(VIZ_GRAPH, timeline, 'Paused').takenEdgeIds;
    expect(taken.has('e-intake-check')).toBe(true);
    expect(taken.has('e-check-approve')).toBe(true);
    expect(taken.has('e-check-fix')).toBe(false);
    expect(taken.has('e-approve-done')).toBe(false);
  });

  it('marks the loop-back edge once the loop head ran again', () => {
    const timeline = makeTimeline({ nodes: [makeStep('check', 'Failed', 1), makeStep('fix', 'Succeeded', 2), makeStep('check', 'Succeeded', 3, { visit: 2 })] });
    const taken = deriveRunOverlay(VIZ_GRAPH, timeline, 'Running').takenEdgeIds;
    expect(taken.has('e-check-fix')).toBe(true);
    expect(taken.has('e-fix-check')).toBe(true);
  });
});

describe('overlay vocabulary', () => {
  it('has a label and a hint for every state', () => {
    for (const state of RUN_OVERLAY_ORDER) {
      expect(RUN_OVERLAY_LABEL[state]).toBeTruthy();
      expect(RUN_OVERLAY_HINT[state]).toBeTruthy();
    }
    expect(RUN_OVERLAY_ORDER).toHaveLength(8);
  });
});
