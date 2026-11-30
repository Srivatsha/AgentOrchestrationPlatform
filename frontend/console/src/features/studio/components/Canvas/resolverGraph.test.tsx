/**
 * File: resolverGraph.test.tsx
 * The real Exception Resolver graph (resolverGraph.ts): its For Each frame holds the whole body, including the decision side branches that
 * loop back with Always edges; the three back-edges draw as the frame's "Next item" line and the exit as "After all items"; the geometry
 * rules hold on the whole graph in both directions.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { computeFrameBounds, NODE_HEIGHT, NODE_WIDTH, type FlowFrameData } from '@flow-canvas';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { GraphCanvas } from './GraphCanvas';
import { computeLayout, type LayoutDirection } from './layout';
import { resolverGraph } from './resolverGraph';

const BODY = ['line_args', 'po_line', 'line_on_po', 'gr_args', 'gr_line', 'gr_found', 'calc_price_variance', 'calc_short_qty', 'note_not_on_po', 'note_missing_gr'];

describe('Exception Resolver For Each', () => {
  it('derives the whole body, the three back-edges and the exit the way the Runner walks them', () => {
    const m = deriveLoopMemberships(resolverGraph()).find((x) => x.loopNodeId === 'each_line')!;
    expect(m.bodyEntryId).toBe('line_args');
    expect([...m.memberIds].sort()).toEqual([...BODY].sort());
    expect(m.loopBackEdges.map((e) => e.edgeId).sort()).toEqual(['c12', 'c13', 'c14']);
    expect(m.exitEdges.map((e) => e.edgeId)).toEqual(['c15']);
    expect(m.memberIds).not.toContain('lines_in');
    expect(m.memberIds).not.toContain('calc_match_summary');
  });

  it.each(['vertical', 'horizontal'] as const)('frames every body step and keeps every other step outside, %s layout', (direction: LayoutDirection) => {
    const graph = resolverGraph();
    const positions = computeLayout(graph, direction);
    const m = deriveLoopMemberships(graph).find((x) => x.loopNodeId === 'each_line')!;
    const frame: FlowFrameData = { id: 'each_line', variant: 'loop', ownerNodeId: 'each_line', memberNodeIds: m.memberIds, collapsed: false, header: { title: 'For each' } };
    const rect = computeFrameBounds([frame], positions, direction).get('each_line')!;
    for (const id of BODY) {
      const p = positions.get(id)!;
      expect(p.x, id).toBeGreaterThanOrEqual(rect.x);
      expect(p.y, id).toBeGreaterThanOrEqual(rect.y);
      expect(p.x + NODE_WIDTH, id).toBeLessThanOrEqual(rect.x + rect.width);
      expect(p.y + NODE_HEIGHT, id).toBeLessThanOrEqual(rect.y + rect.height);
    }
    for (const n of graph.nodes.filter((x) => x.nodeId !== 'each_line' && !BODY.includes(x.nodeId))) {
      const p = positions.get(n.nodeId)!;
      const overlaps = p.x < rect.x + rect.width && p.x + NODE_WIDTH > rect.x && p.y < rect.y + rect.height && p.y + NODE_HEIGHT > rect.y;
      expect(overlaps, n.nodeId).toBe(false);
    }
  });

  it('draws the back-edges as "Next item", the entry as "Each item" and the exit as "After all items", with a filled frame', () => {
    const graph = resolverGraph();
    render(
      <GraphCanvas
        graph={graph}
        nodeTypes={buildNodeTypeRegistry([])}
        positions={computeLayout(graph, 'vertical')}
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
        direction="vertical"
        zoom={1}
        readOnly
      />,
    );
    expect(screen.queryByTestId('flow-frame-empty-each_line')).toBeNull();
    for (const id of ['c12', 'c13', 'c14']) expect(screen.getByTestId(`edge-label-${id}`).textContent, id).toMatch(/Next item/);
    expect(screen.getByTestId('edge-label-c2').textContent).toBe('Each item');
    expect(screen.getByTestId('edge-label-c15').textContent).toBe('After all items');
  });
});
