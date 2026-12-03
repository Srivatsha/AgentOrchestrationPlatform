/**
 * File: GraphCanvas.router.test.tsx
 * Proves the Router on the real canvas (queue step 17.1a): each line carries the name its author gave it as a label, the fallback line reads "<name> (fallback)" and is dashed,
 * an On error connection of a Router still reads "On error", and the Router diamond says how many lines it has ("3 lines", "Draw its lines", "Pick a fallback").
 * Steps: build a small graph (a Router with three lines and a failure route), render it, read the SVG text and the edge style function.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { GraphCanvas } from './GraphCanvas';
import type { NodePosition } from './layout';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { studioEdgeStyle } from './edgeStyle';
import { formatRouterSummary } from './ruleText';

const registry = buildNodeTypeRegistry([]);
const node = (nodeId: string, nodeType: string, properties: Record<string, string> = {}) => ({ nodeId, nodeType, displayName: nodeId, properties });
const edge = (edgeId: string, toNodeId: string, conditionType: 'Always' | 'OnFailure') => ({ edgeId, fromNodeId: 'r', toNodeId, conditionType });
const LINES = JSON.stringify([
  { edgeId: 'e1', name: 'invoice', description: 'An invoice' },
  { edgeId: 'e2', name: 'complaint', description: 'A complaint' },
  { edgeId: 'e3', name: 'other', description: 'Anything else' },
]);

const GRAPH = {
  startNodeId: 'r',
  nodes: [node('r', 'agent.router', { Lines: LINES, FallbackLine: 'other' }), node('a', 'terminal'), node('b', 'terminal'), node('c', 'terminal'), node('f', 'terminal')],
  edges: [edge('e1', 'a', 'Always'), edge('e2', 'b', 'Always'), edge('e3', 'c', 'Always'), edge('ef', 'f', 'OnFailure')],
} as unknown as WorkflowGraph;

const POSITIONS = new Map<string, NodePosition>([
  ['r', { x: 0, y: 150 }],
  ['a', { x: 400, y: 0 }],
  ['b', { x: 400, y: 150 }],
  ['c', { x: 400, y: 300 }],
  ['f', { x: 400, y: 450 }],
]);

describe('GraphCanvas with a Router', () => {
  it('labels each line with its name, the fallback line with "(fallback)", and an On error connection stays On error', () => {
    const { container } = render(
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
      />,
    );
    expect(container.querySelector('svg')).not.toBeNull();
    expect(screen.getByTestId('edge-label-e1')).toHaveTextContent('invoice');
    expect(screen.getByTestId('edge-label-e2')).toHaveTextContent('complaint');
    expect(screen.getByTestId('edge-label-e3')).toHaveTextContent('other (fallback)');
    expect(screen.getByTestId('edge-label-ef')).toHaveTextContent('On error');
    expect(screen.getByTestId('decision-rule-r')).toHaveTextContent('3 lines');
  });
});

describe('Router line edge style', () => {
  const facts = { isCycleMember: false, isLoopClose: false, isSelected: false, sourceTypeId: 'agent.router' };
  it('uses the line name as the label; the fallback line is dashed and says so in words', () => {
    const normal = studioEdgeStyle({ ...facts, edge: { edgeId: 'e1', fromNodeId: 'r', toNodeId: 'a', conditionType: 'Always' }, routerLine: { name: 'invoice', fallback: false } }, undefined);
    expect(normal.label).toBe('invoice');
    expect(normal.dashed).toBe(false);
    const fallback = studioEdgeStyle({ ...facts, edge: { edgeId: 'e3', fromNodeId: 'r', toNodeId: 'c', conditionType: 'Always' }, routerLine: { name: 'other', fallback: true } }, undefined);
    expect(fallback.label).toBe('other (fallback)');
    expect(fallback.dashed).toBe(true);
    expect(fallback.ariaLabel).toContain('other (fallback)');
  });

  it('an On error edge of a Router stays "On error" even if a stale line points at it', () => {
    const style = studioEdgeStyle({ ...facts, edge: { edgeId: 'ef', fromNodeId: 'r', toNodeId: 'f', conditionType: 'OnFailure' }, routerLine: { name: 'x', fallback: false } }, undefined);
    expect(style.label).toBe('On error');
  });
});

describe('formatRouterSummary', () => {
  it('asks for lines, then a fallback, then counts the lines', () => {
    expect(formatRouterSummary({}).text).toBe('Draw its lines');
    expect(formatRouterSummary({ Lines: LINES }).text).toBe('Pick a fallback');
    expect(formatRouterSummary({ Lines: LINES, FallbackLine: 'nope' }).text).toBe('Pick a fallback');
    const done = formatRouterSummary({ Lines: LINES, FallbackLine: 'other' });
    expect(done).toMatchObject({ text: '3 lines', configured: true });
    expect(done.full).toContain('fallback other');
  });
});
