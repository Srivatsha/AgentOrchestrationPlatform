// File: shapes.test.ts
// Proves computeBoundaryPoint's own documented contract for each of the three real shapes
// NodeShape.tsx draws - the exact bug this fixes (a circle's boundary point landing well short of
// the full NODE_WIDTH bounding-box edge EdgeLine used to assume) is asserted directly against the
// same NODE_WIDTH/NODE_HEIGHT constants NodeShape.tsx itself renders with.

import { describe, expect, it } from 'vitest';
import { NODE_HEIGHT, NODE_WIDTH } from './types';
import { computeBoundaryPoint, computeOutPortOffset, nodeCenter, portPoint } from './shapes';

describe('computeBoundaryPoint', () => {
  const position = { x: 0, y: 0 };

  it('circle: the boundary point sits exactly at radius distance from center, well short of the full bounding box edge (the real bug this fixes)', () => {
    const target = { x: 1000, y: nodeCenter(position).y }; // straight out to the right
    const point = computeBoundaryPoint(position, 'circle', target);

    const expectedRadius = NODE_HEIGHT / 2 - 2;
    expect(point.x).toBeCloseTo(NODE_WIDTH / 2 + expectedRadius, 5);
    expect(point.y).toBeCloseTo(NODE_HEIGHT / 2, 5);
    // The real reported bug: the old code connected at x = NODE_WIDTH (200), far past the circle's
    // real edge - prove the fixed point is meaningfully short of that.
    expect(point.x).toBeLessThan(NODE_WIDTH - 1);
  });

  it('circle: the boundary point is correct at a real diagonal angle, not just horizontally', () => {
    const center = nodeCenter(position);
    const target = { x: center.x + 1000, y: center.y + 1000 }; // 45°
    const point = computeBoundaryPoint(position, 'circle', target);

    const r = NODE_HEIGHT / 2 - 2;
    const distanceFromCenter = Math.hypot(point.x - center.x, point.y - center.y);
    expect(distanceFromCenter).toBeCloseTo(r, 5);
  });

  it('diamond: the boundary point going straight right lands exactly on its right vertex (matches NodeShape.tsx\'s own polygon point)', () => {
    const target = { x: 1000, y: nodeCenter(position).y };
    const point = computeBoundaryPoint(position, 'diamond', target);

    expect(point.x).toBeCloseTo(NODE_WIDTH, 5);
    expect(point.y).toBeCloseTo(NODE_HEIGHT / 2, 5);
  });

  it('diamond: the boundary point going straight down lands exactly on its bottom vertex', () => {
    const target = { x: nodeCenter(position).x, y: 1000 };
    const point = computeBoundaryPoint(position, 'diamond', target);

    expect(point.x).toBeCloseTo(NODE_WIDTH / 2, 5);
    expect(point.y).toBeCloseTo(NODE_HEIGHT, 5);
  });

  it('rect: the boundary point going straight right lands exactly on its right edge, flush with the full bounding box (unchanged from the old behavior for rectangles)', () => {
    const target = { x: 1000, y: nodeCenter(position).y };
    const point = computeBoundaryPoint(position, 'rect', target);

    expect(point.x).toBeCloseTo(NODE_WIDTH, 5);
    expect(point.y).toBeCloseTo(NODE_HEIGHT / 2, 5);
  });

  it('rect: a steep diagonal lands on the top/bottom edge, not the side, once the angle is steep enough', () => {
    const center = nodeCenter(position);
    const target = { x: center.x + 1, y: center.y + 1000 }; // nearly straight down
    const point = computeBoundaryPoint(position, 'rect', target);

    expect(point.y).toBeCloseTo(NODE_HEIGHT, 5);
    expect(point.x).toBeGreaterThan(center.x);
    expect(point.x).toBeLessThan(center.x + 1);
  });

  it('degenerate case (coincident centers) returns the center itself rather than NaN/Infinity', () => {
    const point = computeBoundaryPoint(position, 'circle', nodeCenter(position));
    expect(point).toEqual(nodeCenter(position));
  });
});

describe('computeOutPortOffset (drag-to-connect port)', () => {
  it('sits on the right edge midline in horizontal flow and the bottom edge midline in vertical flow', () => {
    expect(computeOutPortOffset('rect', 'horizontal')).toEqual({ x: NODE_WIDTH, y: NODE_HEIGHT / 2 });
    expect(computeOutPortOffset('diamond', 'horizontal')).toEqual({ x: NODE_WIDTH, y: NODE_HEIGHT / 2 });
    expect(computeOutPortOffset('rect', 'vertical')).toEqual({ x: NODE_WIDTH / 2, y: NODE_HEIGHT });
  });

  it('sits ON the circle boundary for terminal nodes, not on the detached bounding box', () => {
    const r = NODE_HEIGHT / 2 - 2;
    expect(computeOutPortOffset('circle', 'horizontal')).toEqual({ x: NODE_WIDTH / 2 + r, y: NODE_HEIGHT / 2 });
    expect(computeOutPortOffset('circle', 'vertical')).toEqual({ x: NODE_WIDTH / 2, y: NODE_HEIGHT / 2 + r });
  });
});

describe('portPoint (side ports)', () => {
  const position = { x: 0, y: 0 };

  it('sits on the middle of each side of a rectangle or diamond', () => {
    for (const shape of ['rect', 'diamond'] as const) {
      expect(portPoint(position, shape, 'right')).toEqual({ x: NODE_WIDTH, y: NODE_HEIGHT / 2 });
      expect(portPoint(position, shape, 'left')).toEqual({ x: 0, y: NODE_HEIGHT / 2 });
      expect(portPoint(position, shape, 'top')).toEqual({ x: NODE_WIDTH / 2, y: 0 });
      expect(portPoint(position, shape, 'bottom')).toEqual({ x: NODE_WIDTH / 2, y: NODE_HEIGHT });
    }
  });

  it('sits on the circle edge, inside the box, for a circle', () => {
    const r = NODE_HEIGHT / 2 - 2;
    expect(portPoint(position, 'circle', 'right')).toEqual({ x: NODE_WIDTH / 2 + r, y: NODE_HEIGHT / 2 });
    expect(portPoint(position, 'circle', 'top')).toEqual({ x: NODE_WIDTH / 2, y: NODE_HEIGHT / 2 - r });
  });
});
