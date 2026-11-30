// File: planLines.ts
// Plans every line of the canvas in one pass, so that lines and their words are decided together instead of one
// at a time: which edges share a lane (bundles.ts), the route of each line around the nodes and captions that are
// not its own ends (routing.ts), and where each word sits (labels.ts). FlowCanvas calls it on every render and hands
// each FlowEdge its piece of the plan; FlowEdge itself stays a drawing of one line. Tests call it directly to check
// that no word sits on a node and no line runs through a box. Pure: no React, no DOM.

import type { FlowEdgeData, FlowEdgeStyle } from './FlowEdge';
import { planBundles, type BundleSlot } from './bundles';
import { nodeRect } from './geometry';
import { placeLabels, type LabelRequest } from './labels';
import { edgeLabelBox, routeEdge, type EdgeRoute } from './routing';
import type { LayoutDirection, NodePosition, Point, Rect, ShapeKind } from './types';

/** What the plan needs to know about a node. */
export interface PlanNode {
  readonly id: string;
  readonly position: NodePosition;
  readonly shape: ShapeKind;
  /** Boxes beyond the node's own box that carry its text, in node-local coordinates. */
  readonly clearBoxes?: readonly Rect[];
}

/** The decided lines and words of a canvas. */
export interface LinePlan {
  /** Edges with their bundle slot (and, on a trunk, the run state of the whole bundle) filled in. Edges not bundled are absent. */
  readonly edges: ReadonlyMap<string, FlowEdgeData>;
  /** The routed corner points of every edge. */
  readonly routes: ReadonlyMap<string, readonly Point[]>;
  /** The full route of every edge (arrowhead and label spots included). */
  readonly fullRoutes: ReadonlyMap<string, EdgeRoute>;
  /** Placed label pill by edge id; null means no label (a duplicate on a bundled lane). Edges whose label the host places itself are absent. */
  readonly labels: ReadonlyMap<string, Rect | null>;
  /** Every box that must stay clear of lines and words: each node's box and its clear boxes, by node id. */
  readonly boxesByNode: ReadonlyMap<string, readonly Rect[]>;
  /** The boxes a line between these two nodes must route around: every box of every other node. */
  readonly obstaclesFor: (fromId: string, toId: string) => Rect[];
  /** Rectangles the canvas must be large enough to hold: boxes, corner points and word pills. */
  readonly extentBoxes: readonly Rect[];
  /** The bundle slots, by edge id. */
  readonly bundles: ReadonlyMap<string, BundleSlot>;
}

/**
 * Plans lines and words for a canvas.
 * @param nodes The visible nodes.
 * @param edges The visible edges.
 * @param direction Which way the flow reads.
 * @param edgeStyle The host's style for an edge.
 * @returns The plan.
 * @remarks
 * Steps:
 * 1. Work out each node's boxes (its own and its clear boxes) in canvas coordinates.
 * 2. Bundle edges that share a bundle key and a target; the trunk of a bundle shows the run state of any member that was taken.
 * 3. Route every edge, around the boxes of the nodes that are not its ends; a bundled edge follows its lane.
 * 4. Place the words: edges with a host-placed pill keep it (and it counts as taken space); auto-placed words are placed in edge order on spots clear of every box, a stub on a bundled lane gets none.
 * 5. Collect the extent of everything drawn.
 */
export function planLines(nodes: readonly PlanNode[], edges: readonly FlowEdgeData[], direction: LayoutDirection, edgeStyle: (edge: FlowEdgeData) => FlowEdgeStyle): LinePlan {
  const nodesById = new Map(nodes.map((n) => [n.id, n]));
  const boxesByNode = new Map<string, Rect[]>();
  for (const n of nodes) {
    boxesByNode.set(n.id, [nodeRect(n.position), ...(n.clearBoxes ?? []).map((b) => ({ x: n.position.x + b.x, y: n.position.y + b.y, width: b.width, height: b.height }))]);
  }
  const styles = new Map(edges.map((e) => [e.id, edgeStyle(e)] as const));
  const positions = new Map(nodes.map((n) => [n.id, n.position]));
  const bundles = planBundles(
    edges.map((e) => ({ id: e.id, from: e.from, to: e.to, key: styles.get(e.id)?.bundleKey, excluded: e.loop === true || e.bypass !== undefined || e.via !== undefined })),
    positions,
    direction,
  );
  const planned = new Map<string, FlowEdgeData>();
  for (const e of edges) {
    const slot = bundles.get(e.id);
    if (!slot) continue;
    const anyTaken = slot.role === 'trunk' && edges.some((m) => slot.memberIds.includes(m.id) && m.runState === 'taken');
    planned.set(e.id, { ...e, bundle: { lane: slot.lane, role: slot.role }, runState: anyTaken ? 'taken' : e.runState });
  }

  const cache = new Map<string, Rect[]>();
  const obstaclesFor = (fromId: string, toId: string): Rect[] => {
    const key = `${fromId}|${toId}`;
    const hit = cache.get(key);
    if (hit) return hit;
    const list: Rect[] = [];
    for (const [id, boxes] of boxesByNode) if (id !== fromId && id !== toId) list.push(...boxes);
    cache.set(key, list);
    return list;
  };

  const routes = new Map<string, readonly Point[]>();
  const fullRoutes = new Map<string, EdgeRoute>();
  const extentBoxes: Rect[] = [];
  for (const boxes of boxesByNode.values()) extentBoxes.push(...boxes);
  for (const e of edges) {
    const from = nodesById.get(e.from);
    const to = nodesById.get(e.to);
    if (!from || !to) continue;
    const style = styles.get(e.id) ?? {};
    const slot = bundles.get(e.id);
    const route = routeEdge({
      from: { position: from.position, shape: from.shape },
      to: { position: to.position, shape: to.shape },
      direction,
      loop: e.loop,
      fromSide: style.sourcePort,
      toSide: style.targetPort,
      trunk: style.trunk,
      bypass: e.bypass,
      loopClearance: e.loopClearance,
      via: e.via,
      obstacles: obstaclesFor(e.from, e.to),
      bundle: slot ? { lane: slot.lane, role: slot.role } : undefined,
    });
    routes.set(e.id, route.points);
    fullRoutes.set(e.id, route);
    for (const p of route.points) extentBoxes.push({ x: p.x, y: p.y, width: 0, height: 0 });
  }

  const labels = new Map<string, Rect | null>();
  const fixed: Rect[] = [];
  const requests: LabelRequest[] = [];
  const shownMerged = new Set<string>();
  for (const e of edges) {
    const style = styles.get(e.id) ?? {};
    const route = fullRoutes.get(e.id);
    if (!route || !style.label) continue;
    if (style.labelAuto) {
      const slot = bundles.get(e.id);
      // Lines merged into one trunk above the same target (trunk 'in') that carry the same word show it once.
      const mergeKey = style.trunk === 'in' ? `${e.to}|${style.label}` : undefined;
      if (slot && slot.role === 'stub') labels.set(e.id, null);
      else if (mergeKey && shownMerged.has(mergeKey)) labels.set(e.id, null);
      else {
        if (mergeKey) shownMerged.add(mergeKey);
        requests.push({ id: e.id, route, text: style.label, atSource: style.labelPosition === 'source' && !slot && !mergeKey });
      }
    } else if (style.labelPill) {
      fixed.push(edgeLabelBox(route, style.label, { atSource: style.labelPosition === 'source', side: style.labelSide }));
    }
  }
  const allBoxes: Rect[] = [];
  for (const boxes of boxesByNode.values()) allBoxes.push(...boxes);
  const placed = placeLabels(requests, allBoxes, fixed, routes);
  for (const [id, rect] of placed) labels.set(id, rect);
  extentBoxes.push(...placed.values(), ...fixed);

  return { edges: planned, routes, fullRoutes, labels, boxesByNode, obstaclesFor, extentBoxes, bundles };
}
