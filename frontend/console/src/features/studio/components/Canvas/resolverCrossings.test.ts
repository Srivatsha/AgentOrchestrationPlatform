// File: resolverCrossings.test.ts
// Crossing reduction on the real Exception Resolver graph (2026-11-29): steps in a layer are ordered to cut line crossings, ends sit
// under their feeders, no forward line climbs, and lines that share a target and a condition enter it as one trunk. The crossing counts
// before (the old layout) and after are logged so a reviewer can read them.

import { describe, expect, it } from 'vitest';
import type { LayoutDirection } from './layout';
import { countCrossings, planFor } from './planHarness';
import { resolverGraph } from './resolverGraph';

const DIRECTIONS: readonly LayoutDirection[] = ['vertical', 'horizontal'];

/** The most crossings the resolver may have after the fix, per direction (measured, with a little slack). */
const MAX_CROSSINGS = { vertical: 4, horizontal: 3 } as const;

describe.each(DIRECTIONS)('Exception Resolver line crossings, %s layout', (direction) => {
  it('crosses far less than the old layout', () => {
    const before = countCrossings(planFor(resolverGraph(), direction, true).plan.routes);
    const after = countCrossings(planFor(resolverGraph(), direction).plan.routes);
    // eslint-disable-next-line no-console
    console.info(`crossings ${direction}: before ${before}, after ${after}`);
    expect(after).toBeLessThan(before);
    expect(after).toBeLessThanOrEqual(MAX_CROSSINGS[direction]);
  });

  it('never sends a forward line upward (or back, in horizontal layout)', () => {
    const { positions, edges } = planFor(resolverGraph(), direction);
    for (const e of edges) {
      if (e.loop) continue;
      const a = positions.get(e.from)!;
      const b = positions.get(e.to)!;
      if (direction === 'vertical') expect(b.y, e.id).toBeGreaterThanOrEqual(a.y);
      else expect(b.x, e.id).toBeGreaterThanOrEqual(a.x);
    }
  });

  it('enters an end node once when several lines into it share a condition', () => {
    const { graph, plan } = planFor(resolverGraph(), direction);
    const ends = graph.nodes.filter((n) => n.nodeType === 'terminal');
    let merged = 0;
    for (const end of ends) {
      const groups = new Map<string, string[]>();
      for (const e of graph.edges.filter((x) => x.toNodeId === end.nodeId)) groups.set(e.conditionType, [...(groups.get(e.conditionType) ?? []), e.edgeId]);
      for (const ids of groups.values()) {
        if (ids.length < 2) continue;
        merged += 1;
        const entries = new Set(
          ids.flatMap((id) => {
            const pts = plan.routes.get(id)!;
            const last = pts[pts.length - 1];
            const prev = pts[pts.length - 2];
            // A bundle stub ends on its lane and has no arrowhead; every other line enters by its last segment, which must end at the same tip, from the same side.
            return plan.fullRoutes.get(id)!.arrowVisible ? [JSON.stringify({ tip: last, horizontal: Math.abs(prev.y - last.y) < 0.5, from: Math.sign(last.x - prev.x) || Math.sign(last.y - prev.y), axis: Math.abs(prev.y - last.y) < 0.5 ? last.y : last.x })] : [];
          }),
        );
        expect(entries.size, `${end.nodeId} ${ids.join(',')}`).toBe(1);
      }
    }
    expect(merged).toBeGreaterThan(0);
  });

  it('shows a shared word once on lines merged into one end', () => {
    const { graph, plan } = planFor(resolverGraph(), direction);
    const into = graph.edges.filter((e) => e.toNodeId === 'end_approved' && e.conditionType === 'OnSuccess').map((e) => e.edgeId);
    expect(into.length).toBeGreaterThan(1);
    const shown = into.filter((id) => plan.labels.get(id) !== null && plan.labels.get(id) !== undefined);
    expect(shown).toHaveLength(1);
  });
});
