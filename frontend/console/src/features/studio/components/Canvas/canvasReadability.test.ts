// File: canvasReadability.test.ts
// Geometry tests for the canvas readability fix (2026-11-29): text stays inside its node, words sit clear of nodes, captions
// and each other, lines never run through a box that is not theirs, On error lines into one end share one lane and enter it
// once, a decision's words stay inside its diamond, and a For Each saved through the API is framed around its whole body.
// The graphs are the fixtures in canvasFixtures.ts, laid out by the same auto layout the canvas uses, in both directions.

import { describe, expect, it } from 'vitest';
import { NODE_HEIGHT, NODE_WIDTH, computeFrameBounds, planLines, segmentHitsRect, type FlowEdgeData, type FlowFrameData, type PlanNode, type Rect } from '@flow-canvas';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { findCycles } from '../../domain/validation/cycles';
import { resolverGraph } from './resolverGraph';
import { apiForEachGraph, decisionChainGraph, performerGraph, twoApprovalsGraph } from './canvasFixtures';
import { studioEdgeStyle } from './edgeStyle';
import { computeLayout, type LayoutDirection } from './layout';
import { shapeKindOf } from './nodeBoundary';
import { cardTextLayout, decisionTextLayout, diamondChord, terminalCaptionLayout } from './nodeText';

const REGISTRY = buildNodeTypeRegistry([]);

/** Plans the lines of a graph the way GraphCanvas feeds the canvas (nodes with caption boxes, edges with Studio's style). */
function planFor(graph: WorkflowGraph, direction: LayoutDirection) {
  const positions = computeLayout(graph, direction);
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
  const facts = new Map<string, Parameters<typeof studioEdgeStyle>[0]>();
  const edges: FlowEdgeData[] = graph.edges.map((e) => {
    const from = positions.get(e.fromNodeId)!;
    const to = positions.get(e.toNodeId)!;
    const isCycleMember = cycles.some((c) => c.has(e.fromNodeId) && c.has(e.toNodeId));
    const isLoopClose = isCycleMember && (direction === 'horizontal' ? to.x <= from.x : to.y <= from.y);
    facts.set(e.edgeId, { edge: e, isCycleMember, isLoopClose, isSelected: false, sourceTypeId: byId.get(e.fromNodeId)?.nodeType, targetTypeId: byId.get(e.toNodeId)?.nodeType, direction, crossOffset: direction === 'horizontal' ? to.y - from.y : to.x - from.x });
    return { id: e.edgeId, from: e.fromNodeId, to: e.toNodeId, loop: isLoopClose };
  });
  const plan = planLines(nodes, edges, direction, (edge) => studioEdgeStyle(facts.get(edge.id)!, undefined));
  return { graph, positions, nodes, edges, plan, direction };
}

const FIXTURES: ReadonlyArray<readonly [string, () => WorkflowGraph]> = [
  ['performer', performerGraph],
  ['api for-each', apiForEachGraph],
  ['decision chain', decisionChainGraph],
  ['two approvals', twoApprovalsGraph],
  ['exception resolver', resolverGraph],
];
const DIRECTIONS: readonly LayoutDirection[] = ['vertical', 'horizontal'];

/** True when two rectangles overlap. */
function overlap(a: Rect, b: Rect): boolean {
  return a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
}

describe('text fits its node', () => {
  const labels = [...performerGraph().nodes, ...apiForEachGraph().nodes, ...decisionChainGraph().nodes].map((n) => n.displayName ?? n.nodeId);

  it.each(labels)('keeps the card title and subtitle inside the node box: %s', (label) => {
    const layout = cardTextLayout(label, 'HITL wait: pauses the run, then a long second part of the subtitle');
    expect(layout.title.length).toBeLessThanOrEqual(2);
    for (const l of [...layout.title, layout.subtitle!]) {
      expect(l.box.x).toBeGreaterThanOrEqual(0);
      expect(l.box.x + l.box.width).toBeLessThanOrEqual(NODE_WIDTH);
      expect(l.box.y).toBeGreaterThanOrEqual(0);
      expect(l.box.y + l.box.height).toBeLessThanOrEqual(NODE_HEIGHT);
    }
  });

  it('cuts a long title with an ellipsis on the second line and keeps short ones whole', () => {
    expect(cardTextLayout('5d. Type the password (secure, from the login) and then some more words after it', undefined).title.at(-1)!.text.endsWith('…')).toBe(true);
    expect(cardTextLayout('Check', undefined).title).toHaveLength(1);
  });

  it.each(labels)('keeps a decision title and rule inside the diamond: %s', (label) => {
    const layout = decisionTextLayout(label, 'amount > 10000?');
    for (const l of [...layout.title, ...(layout.rule ? [layout.rule] : [])]) {
      for (const [x, y] of [
        [l.box.x, l.box.y],
        [l.box.x + l.box.width, l.box.y],
        [l.box.x, l.box.y + l.box.height],
        [l.box.x + l.box.width, l.box.y + l.box.height],
      ]) {
        expect(Math.abs(x - NODE_WIDTH / 2) / (NODE_WIDTH / 2) + Math.abs(y - NODE_HEIGHT / 2) / (NODE_HEIGHT / 2)).toBeLessThanOrEqual(1.001);
      }
    }
    expect(diamondChord(29, 'small')).toBeGreaterThan(80);
  });

  it.each(DIRECTIONS)('puts a terminal caption outside its circle, %s layout', (direction) => {
    const caption = terminalCaptionLayout('Price variance accepted within tolerance', direction);
    expect(caption.lines.length).toBeLessThanOrEqual(2);
    expect(caption.box.x).toBeGreaterThanOrEqual(0);
    expect(caption.box.x + caption.box.width).toBeLessThanOrEqual(NODE_WIDTH);
    if (direction === 'vertical') expect(caption.box.y).toBeGreaterThanOrEqual(NODE_HEIGHT);
    else expect(caption.box.y + caption.box.height).toBeLessThanOrEqual(0);
  });
});

describe.each(FIXTURES)('lines and words of %s', (_name, build) => {
  it.each(DIRECTIONS)('puts no label on a node, a caption or another label, %s layout', (direction) => {
    const { plan } = planFor(build(), direction);
    const placed = [...plan.labels].filter((entry): entry is [string, Rect] => entry[1] !== null);
    expect(placed.length).toBeGreaterThan(0);
    for (const [edgeId, rect] of placed) {
      for (const [nodeId, boxes] of plan.boxesByNode) for (const box of boxes) expect(overlap(rect, box), `${edgeId} on ${nodeId}`).toBe(false);
      for (const [otherId, other] of placed) if (otherId !== edgeId) expect(overlap(rect, other), `${edgeId} on ${otherId}`).toBe(false);
    }
  });

  it.each(DIRECTIONS)('runs no line through a node or caption that is not its own end, %s layout', (direction) => {
    const { plan, edges } = planFor(build(), direction);
    for (const e of edges) {
      if (e.loop) continue;
      const points = plan.routes.get(e.id)!;
      for (const [nodeId, boxes] of plan.boxesByNode) {
        if (nodeId === e.from || nodeId === e.to) continue;
        for (const box of boxes) for (let i = 0; i < points.length - 1; i += 1) expect(segmentHitsRect(points[i], points[i + 1], box, 0), `${e.id} through ${nodeId}`).toBe(false);
      }
    }
  });

  it.each(DIRECTIONS)('keeps every caption and word inside the canvas, %s layout', (direction) => {
    const { plan } = planFor(build(), direction);
    for (const box of plan.extentBoxes) {
      expect(box.x).toBeGreaterThanOrEqual(0);
      expect(box.y).toBeGreaterThanOrEqual(0);
    }
  });
});

describe('On error lines into one end', () => {
  it.each(DIRECTIONS)('share one lane and enter the end once, %s layout', (direction) => {
    const { plan, positions } = planFor(performerGraph(), direction);
    const errors = [...plan.bundles].filter(([id]) => id.endsWith('-fail'));
    expect(errors).toHaveLength(6);
    const trunks = errors.filter(([, slot]) => slot.role === 'trunk');
    expect(trunks).toHaveLength(1);
    const target = positions.get('fail')!;
    const visibleArrows = errors.filter(([id]) => plan.fullRoutes.get(id)!.arrowVisible);
    expect(visibleArrows).toHaveLength(1);
    // Every line ends on the one lane; only the trunk goes on into the end.
    const lane = errors[0][1].lane;
    for (const [id, slot] of errors) {
      const points = plan.routes.get(id)!;
      const last = points[points.length - 1];
      if (slot.role === 'stub') expect(direction === 'vertical' ? last.x : last.y).toBe(lane);
      else {
        expect(last.x).toBeGreaterThanOrEqual(target.x);
        expect(last.x).toBeLessThanOrEqual(target.x + NODE_WIDTH);
      }
    }
    // The label shows once, on the trunk.
    const shown = errors.filter(([id]) => plan.labels.get(id) !== null && plan.labels.get(id) !== undefined);
    expect(shown.map(([id]) => id)).toEqual([trunks[0][0]]);
  });
});

describe('a For Each saved through the API', () => {
  it.each(DIRECTIONS)('is framed around its whole 8-step body, %s layout', (direction) => {
    const graph = apiForEachGraph();
    const [membership] = deriveLoopMemberships(graph);
    expect(membership.bodyEntryId).toBe('b0');
    expect(membership.memberIds).toHaveLength(8);
    expect(membership.loopBackEdges.map((e) => e.fromNodeId)).toEqual(['b7']);
    const positions = computeLayout(graph, direction);
    const frame: FlowFrameData = { id: 'loop', variant: 'loop', ownerNodeId: 'loop', memberNodeIds: membership.memberIds, collapsed: false, header: { title: 'For each' } };
    const rect = computeFrameBounds([frame], positions, direction).get('loop')!;
    for (const id of membership.memberIds) {
      const p = positions.get(id)!;
      expect(p.x).toBeGreaterThanOrEqual(rect.x);
      expect(p.y).toBeGreaterThanOrEqual(rect.y);
      expect(p.x + NODE_WIDTH).toBeLessThanOrEqual(rect.x + rect.width);
      expect(p.y + NODE_HEIGHT).toBeLessThanOrEqual(rect.y + rect.height);
    }
    // Nothing else sits inside the frame, and the after-loop step lies beyond it.
    for (const n of graph.nodes.filter((x) => x.nodeId !== 'loop' && !membership.memberIds.includes(x.nodeId))) {
      const p = positions.get(n.nodeId)!;
      expect(overlap(rect, { x: p.x, y: p.y, width: NODE_WIDTH, height: NODE_HEIGHT }), n.nodeId).toBe(false);
    }
  });
});

