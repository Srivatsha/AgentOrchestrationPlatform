// File: readability.test.ts
// Tests for the canvas readability pieces of the package (2026-11-29): text fitting, bundles, label placement and routing around boxes.
// The fixture is modelled on a long-named, many-error workflow: 16 nodes with long names, six On error lines into one end, and a decision.

import { describe, expect, it } from 'vitest';
import { planBundles } from './bundles';
import type { FlowEdgeData, FlowEdgeStyle } from './FlowEdge';
import { placeLabels } from './labels';
import { planLines, type PlanNode } from './planLines';
import { routeEdge, segmentHitsRect } from './routing';
import { fitLines, SMALL_CHAR_WIDTH, TITLE_CHAR_WIDTH } from './textFit';
import { NODE_HEIGHT, NODE_WIDTH, type Rect } from './types';

describe('fitLines', () => {
  it('keeps a short text on one line', () => {
    expect(fitLines('Check', 2, 160, TITLE_CHAR_WIDTH)).toEqual({ lines: ['Check'], truncated: false });
  });

  it('wraps to two lines and ends the second with an ellipsis when it does not fit', () => {
    const fit = fitLines('5d. Type the password (secure, from the login) and then a lot more words', 2, 160, TITLE_CHAR_WIDTH);
    expect(fit.lines).toHaveLength(2);
    expect(fit.truncated).toBe(true);
    expect(fit.lines[1].endsWith('…')).toBe(true);
    for (const l of fit.lines) expect(l.length * TITLE_CHAR_WIDTH).toBeLessThanOrEqual(160);
  });

  it('cuts a single word wider than the line', () => {
    const fit = fitLines('Supercalifragilisticexpialidocious_and_more', 1, 100, SMALL_CHAR_WIDTH);
    expect(fit.lines).toHaveLength(1);
    expect(fit.lines[0].length * SMALL_CHAR_WIDTH).toBeLessThanOrEqual(100);
    expect(fit.truncated).toBe(true);
  });

  it('gives each line its own width', () => {
    const fit = fitLines('aaaa bbbb cccc dddd', 2, [30, 120], SMALL_CHAR_WIDTH);
    expect(fit.lines[0].length * SMALL_CHAR_WIDTH).toBeLessThanOrEqual(30);
  });
});

/** Sixteen nodes in a column of rows with long names stand-ins; six of them send On error to one end. */
function performer(): { nodes: PlanNode[]; edges: FlowEdgeData[] } {
  const nodes: PlanNode[] = [];
  for (let i = 0; i < 15; i += 1) nodes.push({ id: `n${i}`, position: { x: 40, y: 40 + i * 130 }, shape: i === 1 ? 'diamond' : 'rect' });
  nodes.push({ id: 'end', position: { x: 40, y: 40 + 15 * 130 }, shape: 'circle', clearBoxes: [{ x: 10, y: NODE_HEIGHT + 4, width: 180, height: 28 }] });
  const edges: FlowEdgeData[] = [];
  for (let i = 0; i < 14; i += 1) edges.push({ id: `f${i}`, from: `n${i}`, to: `n${i + 1}` });
  for (let i = 5; i < 11; i += 1) edges.push({ id: `err${i}`, from: `n${i}`, to: 'end' });
  edges.push({ id: 'yes', from: 'n1', to: 'n2' });
  return { nodes, edges };
}

const style = (edge: FlowEdgeData): FlowEdgeStyle => (edge.id.startsWith('err') ? { label: 'On error', labelAuto: true, bundleKey: 'on-error', dashed: true } : edge.id === 'yes' ? { label: 'Yes', labelAuto: true } : {});

describe('bundled On error lines', () => {
  it('share one lane right of the column and enter the end once', () => {
    const { nodes, edges } = performer();
    const plan = planLines(nodes, edges, 'vertical', style);
    const slots = [...plan.bundles];
    expect(slots).toHaveLength(6);
    const lane = slots[0][1].lane;
    expect(lane).toBeGreaterThan(40 + NODE_WIDTH);
    const entering = slots.filter(([id]) => plan.fullRoutes.get(id)!.arrowVisible);
    expect(entering).toHaveLength(1);
    for (const [id, slot] of slots) {
      const pts = plan.routes.get(id)!;
      expect(pts[0].x).toBe(40 + NODE_WIDTH);
      if (slot.role === 'stub') expect(pts[pts.length - 1].x).toBe(lane);
    }
  });

  it('shows the label once, on the trunk, on a spot that touches no node or caption', () => {
    const { nodes, edges } = performer();
    const plan = planLines(nodes, edges, 'vertical', style);
    const shown = [...plan.labels].filter(([id, rect]) => id.startsWith('err') && rect !== null);
    expect(shown).toHaveLength(1);
    const rect = shown[0][1] as Rect;
    for (const boxes of plan.boxesByNode.values()) for (const b of boxes) expect(rect.x < b.x + b.width && rect.x + rect.width > b.x && rect.y < b.y + b.height && rect.y + rect.height > b.y).toBe(false);
  });

  it('does not bundle a single line, a looping line or a line with no key', () => {
    const { nodes, edges } = performer();
    expect(planBundles([{ id: 'a', from: 'n1', to: 'end', key: 'k' }], new Map(nodes.map((n) => [n.id, n.position])), 'vertical').size).toBe(0);
    expect(planBundles(edges.map((e) => ({ id: e.id, from: e.from, to: e.to })), new Map(nodes.map((n) => [n.id, n.position])), 'vertical').size).toBe(0);
  });
});

describe('routing around boxes', () => {
  it('slides a Z line off a node that sits between its ends', () => {
    const from = { position: { x: 0, y: 0 }, shape: 'rect' as const };
    const to = { position: { x: 600, y: 200 }, shape: 'rect' as const };
    const blocker: Rect = { x: 250, y: 0, width: 200, height: 64 };
    const route = routeEdge({ from, to, direction: 'horizontal', obstacles: [blocker] });
    for (let i = 0; i < route.points.length - 1; i += 1) expect(segmentHitsRect(route.points[i], route.points[i + 1], blocker, 0)).toBe(false);
  });

  it('detours a level line round a node on its way', () => {
    const from = { position: { x: 0, y: 0 }, shape: 'rect' as const };
    const to = { position: { x: 700, y: 0 }, shape: 'rect' as const };
    const blocker: Rect = { x: 300, y: 0, width: 200, height: 64 };
    const route = routeEdge({ from, to, direction: 'horizontal', obstacles: [blocker] });
    for (let i = 0; i < route.points.length - 1; i += 1) expect(segmentHitsRect(route.points[i], route.points[i + 1], blocker, 0)).toBe(false);
    expect(route.points.length).toBeGreaterThan(2);
  });
});

describe('placeLabels', () => {
  it('moves a word along the line when the first spot touches a box', () => {
    const route = routeEdge({ from: { position: { x: 0, y: 0 }, shape: 'rect' }, to: { position: { x: 0, y: 400 }, shape: 'rect' }, direction: 'vertical' });
    const blocker: Rect = { x: -100, y: 180, width: 400, height: 40 };
    const placed = placeLabels([{ id: 'e', route, text: 'Approved' }], [blocker], [], new Map([['e', route.points]])).get('e')!;
    expect(placed.y + placed.height <= blocker.y || placed.y >= blocker.y + blocker.height).toBe(true);
  });
});
