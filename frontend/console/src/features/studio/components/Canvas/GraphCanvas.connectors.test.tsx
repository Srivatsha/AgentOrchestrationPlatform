/**
 * File: GraphCanvas.connectors.test.tsx
 * Proves pass B of build-canvas-connectors on the real canvas: a decision's Yes and No lines leave its right and
 * bottom corners with plain-word labels, the rule shows on the diamond ("Set a rule" until configured), a fork and
 * a join are drawn as plus gateways with branches on one trunk, the join shows "waits for all N", and in run view
 * "k of N finished" counts the finished branches.
 * Steps: build a small graph (decision, fork, three branches, join), render it, read the SVG.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { GraphCanvas } from './GraphCanvas';
import { NODE_WIDTH } from './layout';
import type { NodePosition } from './layout';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { RunNodeOverlay } from '../../domain/runs/runOverlay';
import type { WorkflowGraph } from '../../domain/types';

const registry = buildNodeTypeRegistry([]);

const node = (nodeId: string, nodeType: string, properties: Record<string, string> = {}) => ({ nodeId, nodeType, displayName: nodeId, properties });
const edge = (edgeId: string, fromNodeId: string, toNodeId: string, conditionType: 'Always' | 'OnSuccess' | 'OnFailure') => ({ edgeId, fromNodeId, toNodeId, conditionType });

const GRAPH = {
  startNodeId: 'check',
  nodes: [
    node('check', 'decision', { Field: 'match', Operator: 'GreaterThanOrEqual', ExpectedValue: '95%' }),
    node('empty', 'decision'),
    node('fork', 'parallel.fork'),
    node('a', 'toolkit.http'),
    node('b', 'toolkit.http'),
    node('join', 'parallel.join'),
    node('fail', 'toolkit.http'),
  ],
  edges: [
    edge('yes', 'check', 'fork', 'OnSuccess'),
    edge('no', 'check', 'fail', 'OnFailure'),
    edge('fa', 'fork', 'a', 'Always'),
    edge('fb', 'fork', 'b', 'Always'),
    edge('ja', 'a', 'join', 'Always'),
    edge('jb', 'b', 'join', 'Always'),
    edge('ferr', 'fork', 'fail', 'OnFailure'),
  ],
} as unknown as WorkflowGraph;

const POSITIONS = new Map<string, NodePosition>([
  ['check', { x: 0, y: 100 }],
  ['empty', { x: 0, y: 400 }],
  ['fork', { x: 300, y: 100 }],
  ['a', { x: 600, y: 0 }],
  ['b', { x: 600, y: 200 }],
  ['join', { x: 900, y: 100 }],
  ['fail', { x: 300, y: 300 }],
]);

/** Renders the graph, optionally in run view. */
function renderGraph(runOverlay?: ReadonlyMap<string, RunNodeOverlay>) {
  return render(
    <GraphCanvas
      graph={GRAPH}
      nodeTypes={registry}
      positions={POSITIONS}
      selectedNodeIds={new Set()}
      selectedEdgeId={null}
      nodeIdsWithBlockingIssues={new Set()}
      onSelectNode={() => undefined}
      onSelectEdge={() => undefined}
      onSetNodeSelection={() => undefined}
      onClearSelection={() => undefined}
      onAddNextNode={() => undefined}
      onConnectNodes={() => undefined}
      onReconnectEdge={() => undefined}
      onMoveNodes={() => undefined}
      direction="horizontal"
      zoom={1}
      readOnly={Boolean(runOverlay)}
      runOverlay={runOverlay}
    />,
  );
}

/** First point of an edge's path ("M x y ..."). */
function startOf(edgeId: string): { x: number; y: number } {
  const d = screen.getByTestId(`edge-path-${edgeId}`).getAttribute('d') ?? '';
  const [, x, y] = d.match(/^M ([\d.-]+) ([\d.-]+)/) ?? [];
  return { x: Number(x), y: Number(y) };
}

describe('GraphCanvas connectors (pass B)', () => {
  it('sends Yes out of the decision right corner and No out of its bottom corner, with plain words', () => {
    renderGraph();
    expect(startOf('yes')).toEqual({ x: NODE_WIDTH, y: 132 });
    expect(startOf('no')).toEqual({ x: NODE_WIDTH / 2, y: 164 });
    expect(screen.getByTestId('edge-label-yes')).toHaveTextContent('Yes');
    expect(screen.getByTestId('edge-label-no')).toHaveTextContent('No');
    expect(screen.getByTestId('edge-label-ferr')).toHaveTextContent('On error');
    expect(screen.getByRole('button', { name: /Edge yes, Yes/ })).toBeInTheDocument();
  });

  it('shows the rule on the diamond and "Set a rule" when it is unfinished', () => {
    renderGraph();
    expect(screen.getByTestId('decision-rule-check')).toHaveTextContent('match ≥ 95%?');
    expect(screen.getByTestId('decision-rule-empty')).toHaveTextContent('Set a rule');
  });

  it('draws every diamond as four well-formed corner points (owner found a skewed diamond)', () => {
    const { container } = renderGraph();
    const polygons = Array.from(container.querySelectorAll('polygon')).filter((p) => !(p.getAttribute('data-testid') ?? '').includes('arrow'));
    expect(polygons.length).toBeGreaterThan(0);
    for (const polygon of polygons) {
      const pairs = (polygon.getAttribute('points') ?? '').trim().split(/\s+/);
      expect(pairs).toHaveLength(4);
      for (const pair of pairs) expect(pair).toMatch(/^-?\d+(\.\d+)?,-?\d+(\.\d+)?$/);
    }
  });

  it('draws fork and join as plus gateways and gives branches no label', () => {
    renderGraph();
    expect(screen.getByTestId('gateway-plus-fork')).toBeInTheDocument();
    expect(screen.getByTestId('gateway-plus-join')).toBeInTheDocument();
    expect(screen.queryByTestId('gateway-plus-check')).toBeNull();
    expect(screen.queryByTestId('edge-label-fa')).toBeNull();
    expect(startOf('fa')).toEqual(startOf('fb'));
  });

  it('says the join waits for all of its branches, with no progress outside a run', () => {
    renderGraph();
    expect(screen.getByTestId('join-caption-join')).toHaveTextContent('waits for all 2');
    expect(screen.queryByTestId('join-progress-join')).toBeNull();
  });

  it('shows "k of N finished" on the join in run view', () => {
    renderGraph(
      new Map<string, RunNodeOverlay>([
        ['check', 'done'],
        ['fork', 'done'],
        ['a', 'done'],
        ['b', 'running'],
        ['join', 'not-reached'],
      ]),
    );
    expect(screen.getByTestId('join-progress-join')).toHaveTextContent('1 of 2 finished');
  });
});
