/**
 * File: resolverGraph.test.tsx
 * The real Exception Resolver graph (resolverGraph.ts): its For Each frame holds the whole body, including the decision side branches that
 * loop back with Always edges; the three back-edges draw as the frame's "Next item" line and the exit as "After all items"; the geometry
 * rules hold on the whole graph in both directions.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { computeFrameBounds, FRAME_HEADER_HEIGHT, NODE_HEIGHT, NODE_WIDTH, routeEdge, segmentHitsRect, type FlowFrameData, type Point, type Rect } from '@flow-canvas';
import { entryViaFor, exitLaneFor, loopBackClearanceFor } from './loopFrameGeometry';
import { terminalCaptionLayout } from './nodeText';

/** True when any segment of one axis-aligned polyline crosses or touches any segment of the other. */
function polylinesCross(a: readonly Point[], b: readonly Point[]): boolean {
  const box = (p: Point, q: Point): Rect => ({ x: Math.min(p.x, q.x), y: Math.min(p.y, q.y), width: Math.abs(p.x - q.x), height: Math.abs(p.y - q.y) });
  for (let i = 0; i < a.length - 1; i += 1) {
    for (let j = 0; j < b.length - 1; j += 1) {
      const r = box(a[i], a[i + 1]);
      const s = box(b[j], b[j + 1]);
      if (r.x <= s.x + s.width && r.x + r.width >= s.x && r.y <= s.y + s.height && r.y + r.height >= s.y) return true;
    }
  }
  return false;
}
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

  describe.each(['vertical', 'horizontal'] as const)('the exit after all items, %s layout', (direction: LayoutDirection) => {
    const graph = resolverGraph();
    const positions = computeLayout(graph, direction);
    const m = deriveLoopMemberships(graph).find((x) => x.loopNodeId === 'each_line')!;
    const frame: FlowFrameData = { id: 'each_line', variant: 'loop', ownerNodeId: 'each_line', memberNodeIds: m.memberIds, collapsed: false, header: { title: 'For each' } };
    const rect = computeFrameBounds([frame], positions, direction).get('each_line')!;
    const end = (id: string) => ({ position: positions.get(id)!, shape: 'rect' as const });
    const exit = routeEdge({ from: end('each_line'), to: end('calc_match_summary'), direction, bypass: { lane: exitLaneFor(direction, rect) } });
    const entry = routeEdge({ from: end('each_line'), to: end('line_args'), direction, via: entryViaFor(direction, positions.get('each_line')!, positions.get('line_args')!, rect) });
    const backs = ['calc_short_qty', 'note_not_on_po', 'note_missing_gr'].map((id) => routeEdge({ from: end(id), to: end('each_line'), direction, loop: true, loopClearance: loopBackClearanceFor(direction) }));

    it('puts the exit target beyond the whole frame', () => {
      const p = positions.get('calc_match_summary')!;
      if (direction === 'vertical') expect(p.y).toBeGreaterThanOrEqual(rect.y + rect.height);
      else expect(p.x).toBeGreaterThanOrEqual(rect.x + rect.width);
    });

    it('keeps the exit line out of the frame, off the header band, the entry line and the back-edge lanes', () => {
      const header = { x: rect.x, y: rect.y, width: rect.width, height: FRAME_HEADER_HEIGHT };
      for (let i = 0; i < exit.points.length - 1; i += 1) {
        expect(segmentHitsRect(exit.points[i], exit.points[i + 1], rect, 0), `segment ${i} in the frame`).toBe(false);
        expect(segmentHitsRect(exit.points[i], exit.points[i + 1], header, 0)).toBe(false);
      }
      expect(polylinesCross(exit.points, entry.points)).toBe(false);
      for (const back of backs) expect(polylinesCross(exit.points, back.points)).toBe(false);
    });

    it('enters the exit target by its top in vertical layout', () => {
      if (direction === 'vertical') expect(exit.toSide).toBe('top');
    });

    it('has no node, end circle or caption box overlapping another anywhere in the graph', () => {
      const boxes: { id: string; box: Rect }[] = [];
      for (const n of graph.nodes) {
        const p = positions.get(n.nodeId)!;
        boxes.push({ id: n.nodeId, box: { x: p.x, y: p.y, width: NODE_WIDTH, height: NODE_HEIGHT } });
        if (n.nodeType === 'terminal') {
          const c = terminalCaptionLayout(n.displayName ?? n.nodeId, direction).box;
          boxes.push({ id: `${n.nodeId}:caption`, box: { x: p.x + c.x, y: p.y + c.y, width: c.width, height: c.height } });
        }
      }
      for (let i = 0; i < boxes.length; i += 1) {
        for (let j = i + 1; j < boxes.length; j += 1) {
          if (boxes[i].id.split(':')[0] === boxes[j].id.split(':')[0]) continue;
          const a = boxes[i].box;
          const b = boxes[j].box;
          const overlap = a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
          expect(overlap, `${boxes[i].id} and ${boxes[j].id}`).toBe(false);
        }
      }
    });
  });

  it.each(['vertical', 'horizontal'] as const)('keeps the after-loop step beyond the frame even when another line reaches it early, %s layout', (direction: LayoutDirection) => {
    const base = resolverGraph();
    const graph = { ...base, edges: [...base.edges, { edgeId: 'early', fromNodeId: 'lines_in', toNodeId: 'calc_match_summary', conditionType: 'Always' as const }] };
    const positions = computeLayout(graph, direction);
    const m = deriveLoopMemberships(graph).find((x) => x.loopNodeId === 'each_line')!;
    const frame: FlowFrameData = { id: 'each_line', variant: 'loop', ownerNodeId: 'each_line', memberNodeIds: m.memberIds, collapsed: false, header: { title: 'For each' } };
    const rect = computeFrameBounds([frame], positions, direction).get('each_line')!;
    const p = positions.get('calc_match_summary')!;
    if (direction === 'vertical') expect(p.y).toBeGreaterThanOrEqual(rect.y + rect.height);
    else expect(p.x).toBeGreaterThanOrEqual(rect.x + rect.width);
    const ids = [...positions.keys()];
    for (let i = 0; i < ids.length; i += 1) {
      for (let j = i + 1; j < ids.length; j += 1) {
        const a = positions.get(ids[i])!;
        const b = positions.get(ids[j])!;
        expect(a.x < b.x + NODE_WIDTH && a.x + NODE_WIDTH > b.x && a.y < b.y + NODE_HEIGHT && a.y + NODE_HEIGHT > b.y, `${ids[i]} and ${ids[j]}`).toBe(false);
      }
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
