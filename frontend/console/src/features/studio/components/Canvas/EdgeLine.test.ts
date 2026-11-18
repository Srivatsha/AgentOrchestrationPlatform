// File: EdgeLine.test.ts
// Proves computeEdgeCurve's own documented contract (EdgeLine.tsx's own header) - the pure part of
// the "straight line -> smooth cubic Bezier" polish pass that's actually unit-testable without
// rendering any SVG/DOM, per this chunk's own verification guidance (the rendered <path>/live
// curve itself is verified in a real browser instead).

import { describe, expect, it } from 'vitest';
import { computeEdgeCurve } from './EdgeLine';

describe('computeEdgeCurve', () => {
  it('horizontal: two nodes directly in line (same y) produce control points on that same line - an effectively straight curve', () => {
    const curve = computeEdgeCurve({ x: 0, y: 50 }, { x: 240, y: 50 }, 'horizontal');

    expect(curve.control1.y).toBe(50);
    expect(curve.control2.y).toBe(50);
    expect(curve.midpoint.y).toBeCloseTo(50, 5);
  });

  it('horizontal: a branch into a different row still bows the curve, even though its own symmetric construction means the exact midpoint still lands on the straight chord', () => {
    const from = { x: 0, y: 0 };
    const to = { x: 240, y: 200 };
    const curve = computeEdgeCurve(from, to, 'horizontal');

    // Control points reach out along X from their own endpoint's own Y - each one sits well off
    // the straight chord between `from` and `to` (the actual source of the visible S-curve bow),
    // even though this curve's symmetric construction (see computeEdgeCurve's own doc comment)
    // makes the single midpoint sample coincide with the chord's midpoint.
    expect(curve.control1.y).toBe(from.y);
    expect(curve.control2.y).toBe(to.y);
    expect(curve.midpoint).toEqual({ x: (from.x + to.x) / 2, y: (from.y + to.y) / 2 });
  });

  it('horizontal: control points always extend TOWARD the other endpoint, never backward past their own', () => {
    const from = { x: 0, y: 0 };
    const to = { x: 500, y: 100 };
    const curve = computeEdgeCurve(from, to, 'horizontal');

    expect(curve.control1.x).toBeGreaterThan(from.x);
    expect(curve.control1.x).toBeLessThan(to.x);
    expect(curve.control2.x).toBeLessThan(to.x);
    expect(curve.control2.x).toBeGreaterThan(from.x);
  });

  it('horizontal: a "backward" edge (to.x < from.x) still reaches toward the other endpoint, not away from it', () => {
    const from = { x: 300, y: 0 };
    const to = { x: 0, y: 100 };
    const curve = computeEdgeCurve(from, to, 'horizontal');

    expect(curve.control1.x).toBeLessThan(from.x); // reaches toward `to`, i.e. leftward
    expect(curve.control2.x).toBeGreaterThan(to.x); // reaches toward `from`, i.e. rightward
  });

  it('vertical: the main axis swaps to y - two nodes directly in line (same x) stay straight', () => {
    const curve = computeEdgeCurve({ x: 100, y: 0 }, { x: 100, y: 240 }, 'vertical');

    expect(curve.control1.x).toBe(100);
    expect(curve.control2.x).toBe(100);
  });

  it('vertical: a branch into a different column bows the curve along y, not x', () => {
    const from = { x: 0, y: 0 };
    const to = { x: 200, y: 240 };
    const curve = computeEdgeCurve(from, to, 'vertical');

    expect(curve.control1.x).toBe(from.x);
    expect(curve.control2.x).toBe(to.x);
    expect(curve.control1.y).toBeGreaterThan(from.y);
    expect(curve.control2.y).toBeLessThan(to.y);
  });

  it('the curve offset is clamped: a very short edge still gets a visible minimum curve', () => {
    const curve = computeEdgeCurve({ x: 0, y: 0 }, { x: 10, y: 10 }, 'horizontal');
    // CURVE_OFFSET_MIN is 24 - even though the edge itself is only ~14 units long, the control
    // point still reaches out the full minimum amount (clamped, not scaled down further).
    expect(curve.control1.x).toBeCloseTo(24, 5);
  });

  it('the curve offset is clamped: a very long edge never bows further than the maximum', () => {
    const curve = computeEdgeCurve({ x: 0, y: 0 }, { x: 5000, y: 0 }, 'horizontal');
    // CURVE_OFFSET_MAX is 140 - a huge edge's offset ratio (0.35 * 5000 = 1750) is capped.
    expect(curve.control1.x).toBeCloseTo(140, 5);
    expect(curve.control2.x).toBeCloseTo(5000 - 140, 5);
  });
});
