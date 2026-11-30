// File: routing.test.ts
// Proves routeEdge's contract: side ports, straight lines, one bend, two bends through the midpoint,
// rounded corners, the arrowhead aligned with the last segment, and loops routed below the flow.

import { describe, expect, it } from 'vitest';
import { ARROW_LENGTH, CORNER_RADIUS, FAN_TRUNK_GAP, HOP_RADIUS, LOOP_CLEARANCE, arrowheadFor, choosePorts, findHops, roundedPath, routeEdge, trunkCoordinate, edgeLabelBox, LABEL_PILL_HEIGHT } from './routing';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './types';

const rect = (x: number, y: number): { position: NodePosition; shape: 'rect' } => ({ position: { x, y }, shape: 'rect' });
const bends = (path: string) => (path.match(/Q/g) ?? []).length;

describe('choosePorts', () => {
  it('horizontal layout: out the right and in the left when the target is ahead', () => {
    expect(choosePorts({ x: 0, y: 0 }, { x: 240, y: 0 }, 'horizontal')).toEqual({ fromSide: 'right', toSide: 'left' });
    expect(choosePorts({ x: 0, y: 0 }, { x: 240, y: 300 }, 'horizontal')).toEqual({ fromSide: 'right', toSide: 'left' });
  });

  it('horizontal layout: a target in the same column uses bottom and top, or top and bottom when it is higher', () => {
    expect(choosePorts({ x: 0, y: 0 }, { x: 0, y: 110 }, 'horizontal')).toEqual({ fromSide: 'bottom', toSide: 'top' });
    expect(choosePorts({ x: 0, y: 110 }, { x: 0, y: 0 }, 'horizontal')).toEqual({ fromSide: 'top', toSide: 'bottom' });
  });

  it('vertical layout mirrors it: out the bottom and in the top when the target is below', () => {
    expect(choosePorts({ x: 0, y: 0 }, { x: 0, y: 110 }, 'vertical')).toEqual({ fromSide: 'bottom', toSide: 'top' });
    expect(choosePorts({ x: 0, y: 0 }, { x: 240, y: 0 }, 'vertical')).toEqual({ fromSide: 'right', toSide: 'left' });
    expect(choosePorts({ x: 240, y: 0 }, { x: 0, y: 0 }, 'vertical')).toEqual({ fromSide: 'left', toSide: 'right' });
  });
});

describe('routeEdge: ordinary lines', () => {
  it('is straight, with no bend, when the ports line up', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(240, 0), direction: 'horizontal' });
    expect(route.points).toEqual([
      { x: NODE_WIDTH, y: NODE_HEIGHT / 2 },
      { x: 240, y: NODE_HEIGHT / 2 },
    ]);
    expect(bends(route.path)).toBe(0);
  });

  it('leaves the side of the node, not its centre', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(240, 110), direction: 'horizontal' });
    expect(route.points[0]).toEqual({ x: NODE_WIDTH, y: NODE_HEIGHT / 2 });
    expect(route.points[route.points.length - 1]).toEqual({ x: 240, y: 110 + NODE_HEIGHT / 2 });
  });

  it('takes two bends through the midpoint when both ends are horizontal and the rows differ', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(240, 110), direction: 'horizontal' });
    expect(route.points).toHaveLength(4);
    const midX = (NODE_WIDTH + 240) / 2;
    expect(route.points[1]).toEqual({ x: midX, y: NODE_HEIGHT / 2 });
    expect(route.points[2]).toEqual({ x: midX, y: 110 + NODE_HEIGHT / 2 });
    expect(bends(route.path)).toBe(2);
  });

  it('takes two bends through the midpoint in vertical layout too', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(240, 110), direction: 'vertical' });
    expect(route.fromSide).toBe('bottom');
    expect(route.toSide).toBe('top');
    expect(route.points).toHaveLength(4);
    expect(route.points[1].y).toBe(route.points[2].y);
    expect(route.points[1].y).toBe((NODE_HEIGHT + 110) / 2);
  });

  it('takes one bend when one end is horizontal and the other vertical', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(300, 140), direction: 'horizontal', toSide: 'top' });
    expect(route.points).toEqual([
      { x: NODE_WIDTH, y: NODE_HEIGHT / 2 },
      { x: 300 + NODE_WIDTH / 2, y: NODE_HEIGHT / 2 },
      { x: 300 + NODE_WIDTH / 2, y: 140 },
    ]);
    expect(bends(route.path)).toBe(1);
  });

  it('rounds each corner with the corner radius', () => {
    const d = roundedPath(
      [
        { x: 0, y: 0 },
        { x: 100, y: 0 },
        { x: 100, y: 100 },
      ],
      CORNER_RADIUS,
    );
    expect(d).toBe(`M 0 0 L ${100 - CORNER_RADIUS} 0 Q 100 0 100 ${CORNER_RADIUS} L 100 100`);
  });

  it('shrinks the radius on a short segment so corners never overlap', () => {
    const d = roundedPath(
      [
        { x: 0, y: 0 },
        { x: 12, y: 0 },
        { x: 12, y: 100 },
      ],
      CORNER_RADIUS,
    );
    expect(d).toContain('L 6 0 Q 12 0 12 6');
  });

  it('forced sides that point away still give a right-angled line with stubs', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(240, 0), direction: 'horizontal', fromSide: 'left', toSide: 'left' });
    for (let i = 0; i < route.points.length - 1; i += 1) {
      const a = route.points[i];
      const b = route.points[i + 1];
      expect(a.x === b.x || a.y === b.y).toBe(true);
    }
  });
});

describe('arrowheadFor', () => {
  it('points along a horizontal last segment (right = 0 degrees)', () => {
    const arrow = arrowheadFor([
      { x: 0, y: 0 },
      { x: 50, y: 0 },
    ]);
    expect(arrow.tip).toEqual({ x: 50, y: 0 });
    expect(arrow.direction).toEqual({ x: 1, y: 0 });
    expect(arrow.angle).toBe(0);
  });

  it('points down when the last segment runs down, whatever the earlier segments did', () => {
    const arrow = arrowheadFor([
      { x: 0, y: 0 },
      { x: 80, y: 0 },
      { x: 80, y: 60 },
    ]);
    expect(arrow.direction).toEqual({ x: 0, y: 1 });
    expect(arrow.angle).toBe(90);
  });

  it('points up into a node entered from below', () => {
    const arrow = arrowheadFor([
      { x: 80, y: 100 },
      { x: 80, y: 40 },
    ]);
    expect(arrow.angle).toBe(-90);
  });

  it('is aligned with the route: the stroke stops one arrow length short of the tip', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(240, 110), direction: 'horizontal' });
    const last = route.points[route.points.length - 1];
    expect(route.arrow.tip).toEqual(last);
    expect(route.path.endsWith(`L ${240 - ARROW_LENGTH} ${110 + NODE_HEIGHT / 2}`)).toBe(true);
  });
});

describe('routeEdge: loops', () => {
  it('runs underneath the flow: out the source bottom, along below, up into the target bottom', () => {
    const from = rect(480, 0);
    const to = rect(240, 110);
    const route = routeEdge({ from, to, direction: 'horizontal', loop: true });
    const below = 110 + NODE_HEIGHT + LOOP_CLEARANCE;
    expect(route.fromSide).toBe('bottom');
    expect(route.toSide).toBe('bottom');
    expect(route.points).toEqual([
      { x: 480 + NODE_WIDTH / 2, y: NODE_HEIGHT },
      { x: 480 + NODE_WIDTH / 2, y: below },
      { x: 240 + NODE_WIDTH / 2, y: below },
      { x: 240 + NODE_WIDTH / 2, y: 110 + NODE_HEIGHT },
    ]);
    expect(route.arrow.angle).toBe(-90);
    expect(route.labelHorizontal).toBe(true);
  });

  it('goes straight when the two nodes share a column with a clear vertical gap', () => {
    const route = routeEdge({ from: rect(240, 110), to: rect(240, 0), direction: 'horizontal', loop: true });
    expect(route.points).toHaveLength(2);
    expect(route.fromSide).toBe('top');
    expect(route.toSide).toBe('bottom');
  });

  it('vertical layout: runs to the left of both nodes and back in (owner, 2026-11-25)', () => {
    const route = routeEdge({ from: rect(0, 220), to: rect(240, 0), direction: 'vertical', loop: true });
    const left = 0 - LOOP_CLEARANCE;
    expect(route.fromSide).toBe('left');
    expect(route.toSide).toBe('left');
    expect(route.points[1].x).toBe(left);
    expect(route.points[2].x).toBe(left);
    expect(route.arrow.angle).toBe(0);
  });
});

describe('routeEdge: bypass lane (a For Each exit line round its frame)', () => {
  it('horizontal layout: out the source top, along the lane above, down into the target top', () => {
    const route = routeEdge({ from: rect(240, 100), to: rect(960, 100), direction: 'horizontal', bypass: { lane: 20 } });
    expect(route.fromSide).toBe('top');
    expect(route.toSide).toBe('top');
    expect(route.points).toEqual([
      { x: 240 + NODE_WIDTH / 2, y: 100 },
      { x: 240 + NODE_WIDTH / 2, y: 20 },
      { x: 960 + NODE_WIDTH / 2, y: 20 },
      { x: 960 + NODE_WIDTH / 2, y: 100 },
    ]);
    expect(route.arrow.angle).toBe(90);
    expect(route.labelHorizontal).toBe(true);
  });

  it('vertical layout, target well below: out the source right, down the lane, along above the target, into its top', () => {
    const route = routeEdge({ from: rect(140, 0), to: rect(140, 500), direction: 'vertical', bypass: { lane: 460 } });
    expect(route.fromSide).toBe('right');
    expect(route.toSide).toBe('top');
    expect(route.points[1].x).toBe(460);
    expect(route.points[2].x).toBe(460);
    expect(route.arrow.angle).toBe(90);
    expect(route.points[route.points.length - 1]).toEqual({ x: 140 + NODE_WIDTH / 2, y: 500 });
  });

  it('vertical layout, target not clearly below: out the source right, down the lane, back into the target right', () => {
    const route = routeEdge({ from: rect(140, 0), to: rect(140, 100), direction: 'vertical', bypass: { lane: 460 } });
    expect(route.toSide).toBe('right');
    expect(route.arrow.angle).toBe(180);
  });

  it('never runs the lane closer to the nodes than a short stub', () => {
    const route = routeEdge({ from: rect(240, 100), to: rect(960, 100), direction: 'horizontal', bypass: { lane: 95 } });
    expect(route.points[1].y).toBeLessThan(100 - 10);
  });
});

describe('line jumps (Visio style)', () => {
  it('finds a hop where a horizontal segment crosses a vertical segment of another line, clear of both ends', () => {
    const horizontal = [{ x: 0, y: 100 }, { x: 300, y: 100 }];
    const vertical = [{ x: 150, y: 0 }, { x: 150, y: 200 }];
    expect(findHops(horizontal, [vertical])).toEqual([{ x: 150, y: 100 }]);
    expect(findHops(vertical, [horizontal])).toEqual([]);
  });

  it('draws no hop where lines only meet at an end (a shared trunk or port)', () => {
    const horizontal = [{ x: 0, y: 100 }, { x: 300, y: 100 }];
    expect(findHops(horizontal, [[{ x: 300, y: 0 }, { x: 300, y: 200 }]])).toEqual([]);
    expect(findHops(horizontal, [[{ x: 150, y: 100 }, { x: 150, y: 200 }]])).toEqual([]);
  });

  it('draws the hop as a small arc in the path, upward in either travel direction', () => {
    const hop = [{ x: 150, y: 100 }];
    expect(roundedPath([{ x: 0, y: 100 }, { x: 300, y: 100 }], CORNER_RADIUS, hop)).toContain(`A ${HOP_RADIUS} ${HOP_RADIUS} 0 0 1 155 100`);
    expect(roundedPath([{ x: 300, y: 100 }, { x: 0, y: 100 }], CORNER_RADIUS, hop)).toContain(`A ${HOP_RADIUS} ${HOP_RADIUS} 0 0 0 145 100`);
    expect(roundedPath([{ x: 0, y: 100 }, { x: 300, y: 100 }])).not.toContain(' A ');
  });
});

describe('routeEdge: fan-out and fan-in trunks', () => {
  const fork = { position: { x: 0, y: 220 }, shape: 'diamond' as const };
  const join = { position: { x: 960, y: 220 }, shape: 'diamond' as const };

  it('fan-out: every branch turns on the same trunk, FAN_TRUNK_GAP past the fork corner, however far the branch is', () => {
    const near = routeEdge({ from: fork, to: rect(480, 0), direction: 'horizontal', trunk: 'out' });
    const far = routeEdge({ from: fork, to: rect(720, 440), direction: 'horizontal', trunk: 'out' });
    expect(near.points[1].x).toBe(NODE_WIDTH + FAN_TRUNK_GAP);
    expect(far.points[1].x).toBe(NODE_WIDTH + FAN_TRUNK_GAP);
    expect(near.points[0]).toEqual(far.points[0]);
    expect(bends(near.path)).toBe(2);
  });

  it('fan-in: short and long branches turn on one trunk just before the join and share the last run and arrowhead', () => {
    const short = routeEdge({ from: rect(480, 0), to: join, direction: 'horizontal', trunk: 'in' });
    const long = routeEdge({ from: rect(240, 440), to: join, direction: 'horizontal', trunk: 'in' });
    expect(short.points[short.points.length - 2].x).toBe(960 - FAN_TRUNK_GAP);
    expect(long.points[long.points.length - 2].x).toBe(960 - FAN_TRUNK_GAP);
    expect(short.arrow.tip).toEqual(long.arrow.tip);
    expect(short.arrow.angle).toBe(0);
  });

  it('a branch level with the fork stays straight', () => {
    const route = routeEdge({ from: fork, to: rect(480, 220), direction: 'horizontal', trunk: 'out' });
    expect(route.points).toHaveLength(2);
  });

  it('vertical layout mirrors it: the trunk is a horizontal run below the fork bottom corner', () => {
    const vFork = { position: { x: 240, y: 0 }, shape: 'diamond' as const };
    const route = routeEdge({ from: vFork, to: rect(0, 300), direction: 'vertical', trunk: 'out' });
    expect(route.points[1].y).toBe(NODE_HEIGHT + FAN_TRUNK_GAP);
    expect(route.fromSide).toBe('bottom');
    expect(route.toSide).toBe('top');
    const inRoute = routeEdge({ from: rect(0, 0), to: { position: { x: 240, y: 600 }, shape: 'diamond' }, direction: 'vertical', trunk: 'in' });
    expect(inRoute.points[inRoute.points.length - 2].y).toBe(600 - FAN_TRUNK_GAP);
  });

  it('trunkCoordinate falls back to the midpoint when the ends are closer than two gaps', () => {
    expect(trunkCoordinate(0, 40, 'out')).toBe(20);
    expect(trunkCoordinate(0, 200, 'out')).toBe(FAN_TRUNK_GAP);
    expect(trunkCoordinate(0, 200, 'in')).toBe(200 - FAN_TRUNK_GAP);
    expect(trunkCoordinate(200, 0, 'out')).toBe(200 - FAN_TRUNK_GAP);
  });

  it('without a trunk the run stays at the midpoint', () => {
    const route = routeEdge({ from: fork, to: rect(720, 440), direction: 'horizontal' });
    expect(route.points[1].x).toBe((NODE_WIDTH + 720) / 2);
  });
});

describe('routeEdge: explicit via points, loop clearance and label pills', () => {
  it('routes through the given corner points and puts the label on the named run', () => {
    const route = routeEdge({
      from: rect(0, 0),
      to: rect(0, 300),
      direction: 'vertical',
      via: { fromSide: 'bottom', toSide: 'top', labelSegment: 0, points: [{ x: 100, y: 100 }, { x: 260, y: 100 }, { x: 260, y: 280 }, { x: 100, y: 280 }] },
    });
    expect(route.points[0]).toEqual({ x: 100, y: NODE_HEIGHT });
    expect(route.points[route.points.length - 1]).toEqual({ x: 100, y: 300 });
    expect(route.labelPoint).toEqual({ x: 100, y: (NODE_HEIGHT + 100) / 2 });
    expect(route.labelHorizontal).toBe(false);
  });

  it('a loop clearance moves the loop-back lane further out', () => {
    const near = routeEdge({ from: rect(0, 300), to: rect(0, 0), direction: 'vertical', loop: true });
    const far = routeEdge({ from: rect(0, 300), to: rect(0, 0), direction: 'vertical', loop: true, loopClearance: 64 });
    expect(near.points[1].x).toBe(-LOOP_CLEARANCE);
    expect(far.points[1].x).toBe(-64);
  });

  it('sizes a pill from its text, centred on the run, or beside it', () => {
    const route = routeEdge({ from: rect(0, 0), to: rect(400, 0), direction: 'horizontal' });
    const centred = edgeLabelBox(route, 'Each row');
    expect(centred.height).toBe(LABEL_PILL_HEIGHT);
    expect(centred.x + centred.width / 2).toBeCloseTo(route.labelPoint.x);
    expect(centred.y + centred.height / 2).toBeCloseTo(route.labelPoint.y);
    expect(edgeLabelBox(route, 'Each row', { side: 'before' }).y + LABEL_PILL_HEIGHT).toBeLessThan(route.labelPoint.y);
    expect(edgeLabelBox(route, 'After all rows').width).toBeGreaterThan(centred.width);
  });
});
