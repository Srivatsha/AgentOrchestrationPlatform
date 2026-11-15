// File: flowControlNodeTypes.test.ts
// Validation behaviour of the node types the Agent Runner executes natively (wait.timer,
// parallel.fork/join, loop.foreach, workflow.call, notify.webhook) and the shared retry/timeout
// policy, driven through the REAL GraphValidator + registry so the cross-node rules (join needs a
// fork, for-each cycles are bounded) are exercised exactly as Studio runs them.

import { describe, expect, it } from 'vitest';
import type { GraphEdge, GraphNode, WorkflowGraph } from '../types';
import { GraphValidator } from '../validation/GraphValidator';
import { buildNodeTypeRegistry } from './registry';

const registry = buildNodeTypeRegistry(['HttpApi']);

const node = (nodeId: string, nodeType: string, properties: Record<string, string> = {}): GraphNode => ({ nodeId, nodeType, properties });
const edge = (from: string, to: string, conditionType: GraphEdge['conditionType'] = 'Always'): GraphEdge => ({
  edgeId: `${from}->${to}:${conditionType}`,
  fromNodeId: from,
  toNodeId: to,
  conditionType,
});
const graph = (startNodeId: string, nodes: GraphNode[], edges: GraphEdge[]): WorkflowGraph => ({ startNodeId, nodes, edges });
const codes = (g: WorkflowGraph, severity?: 'blocking' | 'warning', ctx?: { currentWorkflowId?: string }) =>
  new GraphValidator(registry, ctx)
    .validate(g)
    .filter((i) => severity === undefined || i.severity === severity)
    .map((i) => i.code);

const WORKFLOW_ID = '11111111-2222-3333-4444-555555555555';

describe('registry', () => {
  it('registers every flow-control and notification type, on the server categories (wait.timer and notify.webhook action; fork, join, for-each, call-workflow and terminal control)', () => {
    for (const id of ['wait.timer', 'notify.webhook']) expect(registry.get(id)?.category).toBe('action');
    for (const id of ['parallel.fork', 'parallel.join', 'loop.foreach', 'workflow.call']) expect(registry.get(id)?.category).toBe('control');
    expect(registry.get('terminal')?.category).toBe('control');
  });

  it('does not let a flow-control node satisfy the "reachable terminal" rule', () => {
    const g = graph('w', [node('w', 'wait.timer', { Duration: '1' })], []);
    expect(codes(g, 'blocking')).toContain('NO_TERMINAL_NODE');
  });
});

describe('wait.timer', () => {
  const valid = graph('w', [node('w', 'wait.timer', { Duration: '30', Unit: 'minutes' }), node('end', 'terminal')], [edge('w', 'end')]);

  it('accepts a positive duration', () => expect(codes(valid, 'blocking')).toEqual([]));

  it.each([
    ['missing', {}, 'MISSING_REQUIRED_PROPERTY'],
    ['zero', { Duration: '0' }, 'WAIT_DURATION_INVALID'],
    ['negative', { Duration: '-3' }, 'WAIT_DURATION_INVALID'],
    ['not a number', { Duration: 'soon' }, 'WAIT_DURATION_INVALID'],
    ['over 7 days', { Duration: '8', Unit: 'days' }, 'WAIT_DURATION_TOO_LONG'],
  ])('rejects a %s duration', (_label, props, code) => {
    const g = graph('w', [node('w', 'wait.timer', props), node('end', 'terminal')], [edge('w', 'end')]);
    expect(codes(g, 'blocking')).toContain(code);
  });

  it('rejects an unknown unit', () => {
    const g = graph('w', [node('w', 'wait.timer', { Duration: '1', Unit: 'fortnights' }), node('end', 'terminal')], [edge('w', 'end')]);
    expect(codes(g, 'blocking')).toContain('INVALID_ENUM_VALUE');
  });
});

describe('parallel.fork / parallel.join', () => {
  const diamond = graph(
    'f',
    [node('f', 'parallel.fork'), node('a', 'toolkit.http', { Url: 'https://x.test' }), node('b', 'toolkit.http', { Url: 'https://y.test' }), node('j', 'parallel.join'), node('end', 'terminal')],
    [edge('f', 'a'), edge('f', 'b'), edge('a', 'j'), edge('b', 'j'), edge('j', 'end')],
  );

  it('accepts a well-formed fork/join diamond', () => expect(codes(diamond, 'blocking')).toEqual([]));

  it('requires a fork to have 2+ branches', () => {
    const g = graph('f', [node('f', 'parallel.fork'), node('a', 'terminal')], [edge('f', 'a')]);
    expect(codes(g, 'blocking')).toContain('FORK_NEEDS_BRANCHES');
  });

  it('does not count an OnFailure edge as a branch (it is the fork-level failure route)', () => {
    const g = graph('f', [node('f', 'parallel.fork'), node('a', 'terminal'), node('h', 'terminal')], [edge('f', 'a'), edge('f', 'h', 'OnFailure')]);
    expect(codes(g, 'blocking')).toContain('FORK_NEEDS_BRANCHES');
  });

  it('accepts two branches plus an OnFailure route', () => {
    const g = graph(
      'f',
      [node('f', 'parallel.fork'), node('a', 'terminal'), node('b', 'terminal'), node('h', 'terminal')],
      [edge('f', 'a'), edge('f', 'b'), edge('f', 'h', 'OnFailure')],
    );
    expect(codes(g, 'blocking')).toEqual([]);
  });

  it('requires a join to have 2+ incoming edges', () => {
    const g = graph('f', [node('f', 'parallel.fork'), node('a', 'parallel.join'), node('b', 'terminal'), node('end', 'terminal')], [edge('f', 'a'), edge('f', 'b'), edge('a', 'end')]);
    expect(codes(g, 'blocking')).toContain('JOIN_NEEDS_INCOMING');
  });

  it('rejects a join that no fork can reach', () => {
    const g = graph(
      's',
      [node('s', 'harness.turn', { SystemInstructions: 'x' }), node('t', 'harness.turn', { SystemInstructions: 'y' }), node('j', 'parallel.join'), node('end', 'terminal')],
      [edge('s', 'j'), edge('t', 'j'), edge('s', 't'), edge('j', 'end')],
    );
    expect(codes(g, 'blocking')).toContain('JOIN_NO_FORK');
  });
});

describe('loop.foreach', () => {
  const loop = (props: Record<string, string> = { Path: 'items' }, extraEdges: GraphEdge[] = []) =>
    graph(
      'l',
      [node('l', 'loop.foreach', props), node('body', 'toolkit.http', { Url: 'https://x.test' }), node('end', 'terminal')],
      [edge('l', 'body', 'OnSuccess'), edge('body', 'l'), edge('l', 'end'), ...extraEdges],
    );

  it('accepts a body that loops back, and does NOT flag the loop-back as an unbounded cycle', () => {
    const issues = codes(loop());
    expect(issues.filter((c) => c === 'CYCLE_NO_EXIT')).toEqual([]);
    expect(codes(loop(), 'blocking')).toEqual([]);
  });

  it('still flags an unbounded cycle that does not involve a for-each', () => {
    const g = graph('a', [node('a', 'harness.turn', { SystemInstructions: 'x' }), node('b', 'harness.turn', { SystemInstructions: 'y' })], [edge('a', 'b'), edge('b', 'a')]);
    expect(codes(g, 'blocking')).toContain('CYCLE_NO_EXIT');
  });

  it('requires a body (OnSuccess) edge', () => {
    const g = graph('l', [node('l', 'loop.foreach', { Path: 'x' }), node('end', 'terminal')], [edge('l', 'end')]);
    expect(codes(g, 'blocking')).toContain('FOREACH_NEEDS_BODY');
  });

  it('rejects two body edges as ambiguous', () => {
    const g = graph(
      'l',
      [node('l', 'loop.foreach'), node('a', 'terminal'), node('b', 'terminal')],
      [edge('l', 'a', 'OnSuccess'), edge('l', 'b', 'OnSuccess')],
    );
    expect(codes(g, 'blocking')).toContain('FOREACH_MULTIPLE_BODY_EDGES');
  });

  it.each(['0', '501', 'many', '2.5'])('rejects MaxItems=%s', (maxItems) => {
    expect(codes(loop({ Path: 'x', MaxItems: maxItems }), 'blocking')).toContain('FOREACH_MAX_ITEMS_INVALID');
  });

  it('accepts MaxItems at the ceiling', () => {
    expect(codes(loop({ Path: 'x', MaxItems: '500' }), 'blocking')).toEqual([]);
  });

  it('warns when the body never loops back', () => {
    const g = graph(
      'l',
      [node('l', 'loop.foreach', { Path: 'x' }), node('body', 'terminal'), node('end', 'terminal')],
      [edge('l', 'body', 'OnSuccess'), edge('l', 'end')],
    );
    expect(codes(g, 'warning')).toContain('FOREACH_BODY_NO_LOOPBACK');
  });
});

describe('workflow.call', () => {
  const call = (props: Record<string, string>) => graph('c', [node('c', 'workflow.call', props), node('end', 'terminal')], [edge('c', 'end', 'OnSuccess')]);

  it('requires a target', () => expect(codes(call({}), 'blocking')).toContain('MISSING_REQUIRED_PROPERTY'));

  it('requires the target to be a workflow id', () => {
    expect(codes(call({ TargetWorkflowId: 'my-workflow' }), 'blocking')).toContain('SUBWORKFLOW_TARGET_NOT_A_WORKFLOW_ID');
  });

  it('accepts a different workflow id', () => {
    const g = call({ TargetWorkflowId: 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee' });
    expect(codes(g, 'blocking', { currentWorkflowId: WORKFLOW_ID })).toEqual([]);
  });

  it('rejects the workflow calling itself (case-insensitively) when the current workflow id is known', () => {
    const g = call({ TargetWorkflowId: WORKFLOW_ID.toUpperCase() });
    expect(codes(g, 'blocking', { currentWorkflowId: WORKFLOW_ID })).toContain('SUBWORKFLOW_SELF_CALL');
  });

  it('does not flag a self-call when the caller did not supply the current workflow id (the runner still refuses it)', () => {
    expect(codes(call({ TargetWorkflowId: WORKFLOW_ID }), 'blocking')).toEqual([]);
  });
});

describe('notify.webhook', () => {
  const notify = (props: Record<string, string>) => graph('n', [node('n', 'notify.webhook', props), node('end', 'terminal')], [edge('n', 'end')]);

  it('accepts url + message', () => expect(codes(notify({ WebhookUrl: 'https://hooks.example.com/x', Message: 'done' }), 'blocking')).toEqual([]));
  it('requires url and message', () => expect(codes(notify({}), 'blocking')).toEqual(['MISSING_REQUIRED_PROPERTY', 'MISSING_REQUIRED_PROPERTY']));
  it('rejects a non-URL', () => expect(codes(notify({ WebhookUrl: 'not a url', Message: 'x' }), 'blocking')).toContain('NOTIFY_URL_INVALID'));
  it('rejects a non-http scheme', () => expect(codes(notify({ WebhookUrl: 'file:///etc/passwd', Message: 'x' }), 'blocking')).toContain('NOTIFY_URL_INVALID'));
  it('warns on plain http', () => expect(codes(notify({ WebhookUrl: 'http://hooks.example.com/x', Message: 'x' }), 'warning')).toContain('NOTIFY_URL_NOT_HTTPS'));
});

describe('retry / timeout policy on action nodes', () => {
  const withPolicy = (type: string, props: Record<string, string>) =>
    graph('a', [node('a', type, props), node('end', 'terminal')], [edge('a', 'end')]);

  it.each([
    ['toolkit.http', { Url: 'https://x.test' }],
    ['harness.turn', { SystemInstructions: 'x' }],
    ['notify.webhook', { WebhookUrl: 'https://x.test', Message: 'm' }],
  ])('%s exposes MaxAttempts/BackoffSeconds/TimeoutSeconds in its schema and accepts valid values', (type, base) => {
    const schema = registry.get(type)!.getPropertySchema();
    expect(Object.keys(schema)).toEqual(expect.arrayContaining(['MaxAttempts', 'BackoffSeconds', 'TimeoutSeconds']));
    expect(codes(withPolicy(type, { ...base, MaxAttempts: '3', BackoffSeconds: '10', TimeoutSeconds: '60' }), 'blocking')).toEqual([]);
  });

  it.each([
    ['MaxAttempts', '0'],
    ['MaxAttempts', '11'],
    ['MaxAttempts', '1.5'],
    ['BackoffSeconds', '-1'],
    ['TimeoutSeconds', '86401'],
    ['TimeoutSeconds', 'fast'],
  ])('rejects %s=%s', (key, value) => {
    expect(codes(withPolicy('toolkit.http', { Url: 'https://x.test', [key]: value }), 'blocking')).toContain('RETRY_POLICY_INVALID');
  });

  it('leaves the policy off decision/terminal/approval schemas', () => {
    for (const id of ['decision', 'terminal', 'approval.human']) {
      expect(Object.keys(registry.get(id)!.getPropertySchema())).not.toContain('MaxAttempts');
    }
  });
});
