// File: planHarness.ts
// Test support: plans the lines of a workflow graph the way GraphCanvas feeds the flow canvas (nodes with their caption boxes, edges with
// Studio's style, merged inputs), so geometry tests can look at routes, labels and bundles without rendering. Also counts line crossings.

import { planLines, type FlowEdgeData, type PlanNode, type Point } from '@flow-canvas';
import type { WorkflowGraph } from '../../domain/types';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { findCycles } from '../../domain/validation/cycles';
import { sharedInputEdgeIds, studioEdgeStyle, type StudioEdgeFacts } from './edgeStyle';
import { computeLayout, type LayoutDirection } from './layout';
import { shapeKindOf } from './nodeBoundary';
import { terminalCaptionLayout } from './nodeText';

const REGISTRY = buildNodeTypeRegistry([]);

/**
 * Plans a graph's lines.
 * @param graph The workflow graph.
 * @param direction Which way the flow reads.
 * @param legacyOrdering Use the layout as it was before crossing reduction (to compare).
 * @returns The positions, plan nodes and edges, and the line plan.
 */
export function planFor(graph: WorkflowGraph, direction: LayoutDirection, legacyOrdering = false) {
  const positions = computeLayout(graph, direction, legacyOrdering);
  const cycles = findCycles(graph);
  const byId = new Map(graph.nodes.map((n) => [n.nodeId, n]));
  const nodes: PlanNode[] = graph.nodes.map((n) => {
    const definition = REGISTRY.get(n.nodeType);
    return {
      id: n.nodeId,
      position: positions.get(n.nodeId)!,
      shape: shapeKindOf(definition),
      clearBoxes: n.nodeType === 'terminal' ? [terminalCaptionLayout(n.displayName ?? n.nodeId, direction).box] : undefined,
    };
  });
  const closes = new Map<string, boolean>();
  for (const e of graph.edges) {
    const from = positions.get(e.fromNodeId)!;
    const to = positions.get(e.toNodeId)!;
    const cyc = cycles.some((c) => c.has(e.fromNodeId) && c.has(e.toNodeId));
    closes.set(e.edgeId, cyc && (direction === 'horizontal' ? to.x <= from.x : to.y <= from.y));
  }
  const merging = sharedInputEdgeIds(graph.edges.map((e) => ({ id: e.edgeId, to: e.toNodeId, conditionType: e.conditionType, loopClose: closes.get(e.edgeId)! })));
  const facts = new Map<string, StudioEdgeFacts>();
  const edges: FlowEdgeData[] = graph.edges.map((e) => {
    const from = positions.get(e.fromNodeId)!;
    const to = positions.get(e.toNodeId)!;
    const isCycleMember = cycles.some((c) => c.has(e.fromNodeId) && c.has(e.toNodeId));
    facts.set(e.edgeId, {
      edge: e,
      isCycleMember,
      isLoopClose: closes.get(e.edgeId)!,
      isSelected: false,
      sourceTypeId: byId.get(e.fromNodeId)?.nodeType,
      targetTypeId: byId.get(e.toNodeId)?.nodeType,
      direction,
      crossOffset: direction === 'horizontal' ? to.y - from.y : to.x - from.x,
      sharedInput: merging.has(e.edgeId),
    });
    return { id: e.edgeId, from: e.fromNodeId, to: e.toNodeId, loop: closes.get(e.edgeId)! };
  });
  const plan = planLines(nodes, edges, direction, (edge) => studioEdgeStyle(facts.get(edge.id)!, undefined));
  return { graph, positions, nodes, edges, plan, direction };
}

/**
 * Counts the places where two different lines cross: a horizontal run of one passes through a vertical run of the other, clear of both runs' ends.
 * @param routes The corner points of every line, by edge id.
 * @returns The number of crossings (lines that merely meet at a shared end, or run along each other, are not counted).
 */
export function countCrossings(routes: ReadonlyMap<string, readonly Point[]>): number {
  const runs: { id: string; a: Point; b: Point }[] = [];
  for (const [id, pts] of routes) for (let i = 0; i < pts.length - 1; i += 1) runs.push({ id, a: pts[i], b: pts[i + 1] });
  let crossings = 0;
  for (const h of runs) {
    if (Math.abs(h.a.y - h.b.y) >= 0.5) continue;
    for (const v of runs) {
      if (v.id === h.id || Math.abs(v.a.x - v.b.x) >= 0.5) continue;
      const x = v.a.x;
      const y = h.a.y;
      const inH = x > Math.min(h.a.x, h.b.x) + 1 && x < Math.max(h.a.x, h.b.x) - 1;
      const inV = y > Math.min(v.a.y, v.b.y) + 1 && y < Math.max(v.a.y, v.b.y) - 1;
      if (inH && inV) crossings += 1;
    }
  }
  return crossings;
}
