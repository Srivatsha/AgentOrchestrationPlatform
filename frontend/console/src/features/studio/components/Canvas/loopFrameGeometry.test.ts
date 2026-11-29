// File: loopFrameGeometry.test.ts
// Proves, with real layout, frame and routing geometry, that on the run page the line into a For Each body does not cross the frame's
// header band (title, subtitle, progress bar) and that the "k of m done" pill sits clear of every line, in both layouts.
// Also pins that Studio keeps the centred caption it always had.

import { describe, expect, it } from 'vitest';
import { FRAME_HEADER_HEIGHT, NODE_HEIGHT, NODE_WIDTH, computeFrameBounds, routeEdge, type FlowFrameData, type Point, type Rect } from '@flow-canvas';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import { rowsLoopGraph } from '../../domain/loops/loopFixtures';
import { computeLayout } from './layout';
import { captionPlacement, entryLaneFor } from './loopFrameGeometry';

/** True when an axis-aligned segment passes through the inside of the rectangle. */
function segmentHitsRect(a: Point, b: Point, r: Rect): boolean {
  const x1 = Math.min(a.x, b.x);
  const x2 = Math.max(a.x, b.x);
  const y1 = Math.min(a.y, b.y);
  const y2 = Math.max(a.y, b.y);
  return x1 < r.x + r.width && x2 > r.x && y1 < r.y + r.height && y2 > r.y;
}

/** True when any segment of the polyline passes through the rectangle. */
function polylineHitsRect(points: readonly Point[], r: Rect): boolean {
  return points.some((p, i) => i > 0 && segmentHitsRect(points[i - 1], p, r));
}

/** The pill's box in canvas units from its anchor, estimating 7 units per character. */
function pillBox(nodeX: number, nodeY: number, text: string, runView: boolean): Rect {
  const place = captionPlacement(NODE_HEIGHT, runView);
  const width = text.length * 7;
  const left = place.anchor === 'end' ? place.x - width : place.anchor === 'middle' ? place.x - width / 2 : place.x;
  return { x: nodeX + left, y: nodeY + place.y - 12, width, height: 16 };
}

describe.each(['horizontal', 'vertical'] as const)('For Each frame geometry, %s layout', (direction) => {
  const graph = rowsLoopGraph();
  const positions = computeLayout(graph, direction);
  const membership = deriveLoopMemberships(graph)[0];
  const frame: FlowFrameData = { id: 'loop', variant: 'loop', ownerNodeId: 'loop', memberNodeIds: membership.memberIds, collapsed: false, header: { title: 'For each row', subtitle: 'rows' }, progress: { value: 3, max: 8, text: 'Row 4 of 8, 3 done, 0 failed' } };
  const rect = computeFrameBounds([frame], positions, direction).get('loop')!;
  const header: Rect = { x: rect.x, y: rect.y, width: rect.width, height: FRAME_HEADER_HEIGHT };
  const end = (id: string) => ({ position: positions.get(id)!, shape: 'rectangle' as const });

  it('routes the line into the body below the header band', () => {
    const lane = entryLaneFor(direction, rect);
    const route = routeEdge({ from: end('loop'), to: end('a'), direction, bypass: lane === undefined ? undefined : { lane } });
    expect(polylineHitsRect(route.points, header)).toBe(false);
  });

  it('the old straight entry line crossed the header band in vertical layout (why the lane exists)', () => {
    if (direction !== 'vertical') return;
    const route = routeEdge({ from: end('loop'), to: end('a'), direction });
    expect(polylineHitsRect(route.points, header)).toBe(true);
  });

  it('keeps the exit line off the header band too', () => {
    const lane = direction === 'horizontal' ? rect.y - 28 : rect.x + rect.width + 28;
    const route = routeEdge({ from: end('loop'), to: end('end'), direction, bypass: { lane } });
    expect(polylineHitsRect(route.points, header)).toBe(false);
  });

  it('puts the done pill of every body step clear of every line in the graph', () => {
    const routes = graph.edges.map((e) => {
      const closes = direction === 'horizontal' ? positions.get(e.toNodeId)!.x <= positions.get(e.fromNodeId)!.x : positions.get(e.toNodeId)!.y <= positions.get(e.fromNodeId)!.y;
      return routeEdge({ from: end(e.fromNodeId), to: end(e.toNodeId), direction, loop: closes });
    });
    for (const id of membership.memberIds) {
      const p = positions.get(id)!;
      const box = pillBox(p.x, p.y, '12 of 120 done', true);
      for (const route of routes) expect(polylineHitsRect(route.points, box)).toBe(false);
    }
  });
});

describe('caption placement', () => {
  it('the old centred pill did sit on the line leaving the bottom port (why the run view moves it)', () => {
    const box = pillBox(0, 0, '5 of 8 done', false);
    expect(segmentHitsRect({ x: NODE_WIDTH / 2, y: NODE_HEIGHT }, { x: NODE_WIDTH / 2, y: NODE_HEIGHT + 60 }, box)).toBe(true);
  });

  it('Studio keeps the centred caption', () => {
    expect(captionPlacement(NODE_HEIGHT, false)).toEqual({ x: NODE_WIDTH / 2, y: NODE_HEIGHT + 14, anchor: 'middle' });
  });
});
