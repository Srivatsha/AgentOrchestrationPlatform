// File: GraphSimulator.flowControl.test.ts
// Dry-run behaviour for the flow-control node types: forks walk every branch, the timer is instant,
// for-each runs a bounded mocked iteration, workflow.call is mocked with a clear summary, and none
// of it can hang or touch the network.

import { describe, expect, it, vi } from 'vitest';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { GraphEdge, GraphNode, WorkflowGraph } from '../types';
import { GraphSimulator } from './GraphSimulator';

const simulator = new GraphSimulator(buildNodeTypeRegistry(['HttpApi']));

const node = (nodeId: string, nodeType: string, properties: Record<string, string> = {}): GraphNode => ({ nodeId, nodeType, properties });
const edge = (from: string, to: string, conditionType: GraphEdge['conditionType'] = 'Always'): GraphEdge => ({
  edgeId: `${from}->${to}:${conditionType}`,
  fromNodeId: from,
  toNodeId: to,
  conditionType,
});
const graph = (startNodeId: string, nodes: GraphNode[], edges: GraphEdge[]): WorkflowGraph => ({ startNodeId, nodes, edges });
const ids = (g: WorkflowGraph) => simulator.run(g).steps.map((s) => s.nodeId);

const turn = (id: string) => node(id, 'harness.turn', { SystemInstructions: 'x' });

describe('wait.timer', () => {
  it('is simulated instantly: no timers are created and the walk continues', () => {
    vi.useFakeTimers();
    const setTimeoutSpy = vi.spyOn(globalThis, 'setTimeout');
    const g = graph('w', [node('w', 'wait.timer', { Duration: '3', Unit: 'days' }), node('end', 'terminal')], [edge('w', 'end')]);

    const result = simulator.run(g);

    expect(setTimeoutSpy).not.toHaveBeenCalled();
    expect(result.steps.map((s) => s.nodeId)).toEqual(['w', 'end']);
    expect(result.steps[0].summary).toContain('3 days');
    expect(result.steps[0].summary).toContain('does not wait');
    expect(result.haltedReason).toBe('reached-terminal');
    vi.useRealTimers();
  });
});

describe('parallel.fork / parallel.join', () => {
  const diamond = graph(
    'f',
    [node('f', 'parallel.fork'), turn('a'), turn('a2'), turn('b'), node('j', 'parallel.join'), turn('after'), node('end', 'terminal')],
    [edge('f', 'a'), edge('a', 'a2'), edge('f', 'b'), edge('a2', 'j'), edge('b', 'j'), edge('j', 'after'), edge('after', 'end')],
  );

  it('walks ALL branches, releases the join once, then continues', () => {
    const result = simulator.run(diamond);

    expect(result.steps.map((s) => s.nodeId)).toEqual(['f', 'a', 'a2', 'b', 'j', 'after', 'end']);
    expect(result.steps.filter((s) => s.nodeId === 'j')).toHaveLength(1);
    expect(result.steps.filter((s) => s.nodeId === 'after')).toHaveLength(1);
    expect(result.haltedReason).toBe('reached-terminal');
  });

  it('labels each branch step with its branch so the trace shows what ran in parallel', () => {
    const steps = simulator.run(diamond).steps;
    expect(steps.find((s) => s.nodeId === 'a')?.branch).toBe('branch 1');
    expect(steps.find((s) => s.nodeId === 'a2')?.branch).toBe('branch 1');
    expect(steps.find((s) => s.nodeId === 'b')?.branch).toBe('branch 2');
    expect(steps.find((s) => s.nodeId === 'after')?.branch).toBeUndefined();
  });

  it('a fork with only one branch fails and follows its OnFailure edge', () => {
    const g = graph(
      'f',
      [node('f', 'parallel.fork'), turn('only'), turn('handler'), node('end', 'terminal')],
      [edge('f', 'only'), edge('f', 'handler', 'OnFailure'), edge('handler', 'end')],
    );
    const result = simulator.run(g);
    expect(result.steps.map((s) => [s.nodeId, s.outcome])).toEqual([['f', 'failed'], ['handler', 'succeeded'], ['end', 'succeeded']]);
  });

  it('branches that each end at their own terminal (no join) finish the run', () => {
    const g = graph('f', [node('f', 'parallel.fork'), node('t1', 'terminal'), node('t2', 'terminal')], [edge('f', 't1'), edge('f', 't2')]);
    const result = simulator.run(g);
    expect(result.steps.map((s) => s.nodeId)).toEqual(['f', 't1', 't2']);
    expect(result.haltedReason).toBe('reached-terminal');
  });

  it('mixed outcomes (one branch reaches the join, one ends elsewhere) fail the fork', () => {
    const g = graph(
      'f',
      [node('f', 'parallel.fork'), turn('a'), node('t', 'terminal'), node('j', 'parallel.join'), node('end', 'terminal')],
      [edge('f', 'a'), edge('f', 't'), edge('a', 'j'), edge('j', 'end')],
    );
    const result = simulator.run(g);
    const forkSteps = result.steps.filter((s) => s.nodeId === 'f');
    expect(forkSteps.at(-1)?.outcome).toBe('failed');
    expect(result.steps.some((s) => s.nodeId === 'j')).toBe(false);
  });

  it('a join with no fork around it is a failed step, not a silent pass', () => {
    const g = graph('j', [node('j', 'parallel.join'), node('end', 'terminal')], [edge('j', 'end')]);
    const result = simulator.run(g);
    expect(result.steps[0]).toMatchObject({ nodeId: 'j', outcome: 'failed' });
  });

  it('nested forks release the inner join then the outer join', () => {
    const g = graph(
      'f1',
      [node('f1', 'parallel.fork'), node('f2', 'parallel.fork'), turn('x'), turn('y'), node('j2', 'parallel.join'), turn('z'), node('j1', 'parallel.join'), node('end', 'terminal')],
      [edge('f1', 'f2'), edge('f1', 'z'), edge('f2', 'x'), edge('f2', 'y'), edge('x', 'j2'), edge('y', 'j2'), edge('j2', 'j1'), edge('z', 'j1'), edge('j1', 'end')],
    );
    const result = simulator.run(g);
    expect(result.steps.filter((s) => s.nodeId === 'j2')).toHaveLength(1);
    expect(result.steps.filter((s) => s.nodeId === 'j1')).toHaveLength(1);
    expect(result.steps.at(-1)?.nodeId).toBe('end');
    expect(result.haltedReason).toBe('reached-terminal');
  });
});

describe('loop.foreach', () => {
  const loop = (props: Record<string, string> = { Path: 'items' }) =>
    graph(
      'l',
      [node('l', 'loop.foreach', props), turn('body'), turn('after'), node('end', 'terminal')],
      [edge('l', 'body', 'OnSuccess'), edge('body', 'l'), edge('l', 'after'), edge('after', 'end')],
    );

  it('runs a bounded number of mocked iterations, then continues after the loop', () => {
    const result = simulator.run(loop());

    expect(ids(loop()).filter((id) => id === 'body')).toHaveLength(3);
    expect(result.steps.filter((s) => s.nodeId === 'l')).toHaveLength(1);
    expect(result.steps.filter((s) => s.nodeId === 'body').map((s) => s.branch)).toEqual(['iteration 1/3', 'iteration 2/3', 'iteration 3/3']);
    expect(result.steps.at(-1)?.nodeId).toBe('end');
    expect(result.haltedReason).toBe('reached-terminal');
    expect(result.steps[0].summary).toContain('mocked iteration');
  });

  it('respects a smaller MaxItems', () => {
    expect(ids(loop({ Path: 'items', MaxItems: '2' })).filter((id) => id === 'body')).toHaveLength(2);
  });

  it('a for-each with no body fails and does not take the after-loop edge', () => {
    const g = graph('l', [node('l', 'loop.foreach'), turn('after'), node('end', 'terminal')], [edge('l', 'after'), edge('after', 'end')]);
    const result = simulator.run(g);
    expect(result.steps[0]).toMatchObject({ nodeId: 'l', outcome: 'failed' });
    expect(result.steps.some((s) => s.nodeId === 'after')).toBe(false);
  });

  it('never exceeds the global safety ceiling even with a huge body inside the loop', () => {
    const g = graph(
      'l',
      [node('l', 'loop.foreach', { MaxItems: '500' }), turn('body'), node('end', 'terminal')],
      [edge('l', 'body', 'OnSuccess'), edge('body', 'l'), edge('l', 'end')],
    );
    expect(simulator.run(g).steps.length).toBeLessThanOrEqual(200);
  });
});

describe('workflow.call and notify.webhook', () => {
  it('mocks the sub-workflow with a summary naming the target, and continues', () => {
    const target = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
    const g = graph('c', [node('c', 'workflow.call', { TargetWorkflowId: target }), node('end', 'terminal')], [edge('c', 'end', 'OnSuccess')]);

    const result = simulator.run(g);

    expect(result.steps[0].summary).toContain(target);
    expect(result.steps[0].summary).toContain('not executed');
    expect(result.steps.map((s) => s.nodeId)).toEqual(['c', 'end']);
  });

  it('mocks a notification (nothing is sent) without any network call', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    const g = graph('n', [node('n', 'notify.webhook', { WebhookUrl: 'https://hooks.example.com/x', Message: 'hi' }), node('end', 'terminal')], [edge('n', 'end')]);

    const result = simulator.run(g);

    expect(result.steps[0].summary).toContain('nothing was sent');
    expect(fetchMock).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });
});
