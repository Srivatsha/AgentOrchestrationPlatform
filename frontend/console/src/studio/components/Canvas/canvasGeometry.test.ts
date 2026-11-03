// File: canvasGeometry.test.ts
// Proves the pure canvas math: marquee hit-testing, group translate/nudge clamping, fit-to-screen,
// center-scroll, and the minimap's forward/inverse transform.

import { describe, expect, it } from 'vitest';
import {
  computeCenterScroll,
  computeContentSize,
  computeFit,
  computeMinimapTransform,
  computeNodeBounds,
  minimapPointToContent,
  nodesInRect,
  nudgePositions,
  rectFromPoints,
  translatePositions,
} from './canvasGeometry';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './layout';

const positions = new Map<string, NodePosition>([
  ['a', { x: 40, y: 40 }],
  ['b', { x: 280, y: 40 }],
  ['c', { x: 280, y: 400 }],
]);

describe('rectFromPoints', () => {
  it('normalizes corners dragged right-to-left / bottom-to-top', () => {
    expect(rectFromPoints({ x: 100, y: 90 }, { x: 20, y: 10 })).toEqual({ x: 20, y: 10, width: 80, height: 80 });
  });
});

describe('nodesInRect (marquee hit-testing)', () => {
  it('selects nodes whose box merely overlaps the marquee', () => {
    // Clips only the right edge of node a (x 40..240) and nothing else.
    expect(nodesInRect(positions, { x: 230, y: 50, width: 20, height: 10 })).toEqual(['a']);
  });

  it('selects every node a large marquee touches', () => {
    expect(nodesInRect(positions, { x: 0, y: 0, width: 600, height: 150 }).sort()).toEqual(['a', 'b']);
  });

  it('selects nothing for an empty-canvas marquee and for edge-touching (not overlapping) boxes', () => {
    expect(nodesInRect(positions, { x: 600, y: 600, width: 50, height: 50 })).toEqual([]);
    // Marquee starts exactly where node a ends (x = 40 + NODE_WIDTH): touching, not overlapping.
    expect(nodesInRect(positions, { x: 40 + NODE_WIDTH, y: 40, width: 10, height: 10 })).toEqual([]);
  });
});

describe('translatePositions / nudgePositions', () => {
  it('moves only the requested nodes, preserving their relative arrangement', () => {
    const moved = translatePositions(positions, ['a', 'b'], 15, -5);
    expect(moved.get('a')).toEqual({ x: 55, y: 35 });
    expect(moved.get('b')).toEqual({ x: 295, y: 35 });
    expect(moved.has('c')).toBe(false);
  });

  it('clamps the SHARED delta so the group stops at the origin without distorting itself', () => {
    const moved = translatePositions(positions, ['a', 'b'], -100, 0);
    // a is the leftmost (x=40) so the whole group may only move left by 40.
    expect(moved.get('a')).toEqual({ x: 0, y: 40 });
    expect(moved.get('b')).toEqual({ x: 240, y: 40 });
  });

  it('ignores unknown ids and handles an empty selection', () => {
    expect(translatePositions(positions, ['nope'], 10, 10).size).toBe(0);
    expect(translatePositions(positions, [], 10, 10).size).toBe(0);
  });

  it('nudges by 10, or 50 with Shift, in the pressed direction', () => {
    expect(nudgePositions(positions, ['b'], 'right', false).get('b')).toEqual({ x: 290, y: 40 });
    expect(nudgePositions(positions, ['b'], 'left', true).get('b')).toEqual({ x: 230, y: 40 });
    expect(nudgePositions(positions, ['b'], 'down', false).get('b')).toEqual({ x: 280, y: 50 });
    expect(nudgePositions(positions, ['b'], 'up', true).get('b')).toEqual({ x: 280, y: 0 });
  });

  it('nudges a multi-selection together (one map, so one persisted save)', () => {
    const moved = nudgePositions(positions, ['a', 'c'], 'down', true);
    expect(moved.get('a')).toEqual({ x: 40, y: 90 });
    expect(moved.get('c')).toEqual({ x: 280, y: 450 });
  });

  it('does not nudge past the origin', () => {
    expect(nudgePositions(new Map([['z', { x: 4, y: 4 }]]), ['z'], 'left', true).get('z')).toEqual({ x: 0, y: 4 });
  });
});

describe('computeContentSize / computeNodeBounds', () => {
  it('sizes content past the furthest node and floors at 400x300', () => {
    expect(computeContentSize(positions)).toEqual({ width: 540, height: 540 });
    expect(computeContentSize(new Map())).toEqual({ width: 400, height: 300 });
  });

  it('bounds the nodes tightly and returns null when empty', () => {
    expect(computeNodeBounds(positions)).toEqual({ x: 40, y: 40, width: 280 - 40 + NODE_WIDTH, height: 400 - 40 + NODE_HEIGHT });
    expect(computeNodeBounds(new Map())).toBeNull();
  });
});

describe('computeFit (fit-to-screen)', () => {
  const opts = { padding: 40, minZoom: 0.4, maxZoom: 1 };
  const bounds = { x: 40, y: 40, width: 1000, height: 500 };

  it('picks the zoom that fits the limiting axis inside the padded viewport', () => {
    // avail 720x420 -> min(0.72, 0.84) = 0.72
    const fit = computeFit(bounds, { width: 800, height: 500 }, opts)!;
    expect(fit.zoom).toBe(0.72);
  });

  it('clamps to the zoom limits', () => {
    expect(computeFit(bounds, { width: 100, height: 100 }, opts)!.zoom).toBe(0.4);
    expect(computeFit({ x: 0, y: 0, width: 100, height: 100 }, { width: 2000, height: 2000 }, opts)!.zoom).toBe(1);
  });

  it('centers on the axis with spare room and never scrolls negative', () => {
    const fit = computeFit({ x: 40, y: 40, width: 200, height: 100 }, { width: 1000, height: 600 }, opts)!;
    expect(fit.zoom).toBe(1);
    // spare X = (1000-200)/2 = 400 -> left = 40 - 400 < 0 -> 0
    expect(fit.scrollLeft).toBe(0);
    expect(fit.scrollTop).toBe(0);
    const big = computeFit({ x: 500, y: 500, width: 1000, height: 1000 }, { width: 500, height: 500 }, opts)!;
    expect(big.scrollLeft).toBeCloseTo(500 * big.zoom - Math.max(0, 500 - 1000 * big.zoom) / 2);
  });

  it('returns null for an empty graph or an unmeasured viewport', () => {
    expect(computeFit(null, { width: 800, height: 600 }, opts)).toBeNull();
    expect(computeFit(bounds, { width: 0, height: 0 }, opts)).toBeNull();
  });
});

describe('computeCenterScroll (search reveal)', () => {
  it('centers the node center in the viewport at the current zoom', () => {
    const s = computeCenterScroll({ x: 1000, y: 800 }, 1, { width: 600, height: 400 });
    expect(s).toEqual({ left: 1000 + NODE_WIDTH / 2 - 300, top: 800 + NODE_HEIGHT / 2 - 200 });
    const z = computeCenterScroll({ x: 1000, y: 800 }, 0.5, { width: 600, height: 400 });
    expect(z.left).toBe((1000 + NODE_WIDTH / 2) * 0.5 - 300);
  });

  it('clamps to 0 for nodes near the origin', () => {
    expect(computeCenterScroll({ x: 0, y: 0 }, 1, { width: 2000, height: 2000 })).toEqual({ left: 0, top: 0 });
  });
});

describe('minimap transform', () => {
  it('scales uniformly and letterboxes the shorter axis', () => {
    const t = computeMinimapTransform({ width: 800, height: 200 }, { width: 160, height: 100 });
    expect(t.scale).toBe(0.2);
    expect(t.offsetX).toBe(0);
    expect(t.offsetY).toBe(30);
  });

  it('minimapPointToContent inverts the draw transform', () => {
    const t = computeMinimapTransform({ width: 800, height: 200 }, { width: 160, height: 100 });
    // content (400, 100) draws at (400*0.2+0, 100*0.2+30) = (80, 50)
    expect(minimapPointToContent({ x: 80, y: 50 }, t)).toEqual({ x: 400, y: 100 });
  });
});
