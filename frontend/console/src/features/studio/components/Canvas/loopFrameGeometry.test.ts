// File: loopFrameGeometry.test.ts
// Proves, with real layout, frame and routing geometry, that the three lines of a For Each and their label pills are clear of everything,
// in both layouts: no label box touches a node, a frame edge or another label; the line into the body and the exit line never share a
// lane; no line crosses the frame's header band or a step's "k of m done" pill (or another line's label); the loop-back keeps clear of the
// frame; and a COLLAPSED For Each's one visible line is the labelled exit, clear of the "n steps inside" caption.
// Also pins that Studio keeps the centred caption it always had.

import { describe, expect, it } from 'vitest';
import { FRAME_HEADER_HEIGHT, NODE_HEIGHT, NODE_WIDTH, computeFrameBounds, edgeLabelBox, routeEdge, type EdgeRoute, type FlowFrameData, type Point, type Rect } from '@flow-canvas';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import { rowsLoopGraph } from '../../domain/loops/loopFixtures';
import { loopWordsFor } from '../../domain/loops/loopWording';
import { computeLayout } from './layout';
import { captionPlacement, entryViaFor, exitLaneFor, loopBackClearanceFor } from './loopFrameGeometry';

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

/** True when the two rectangles overlap (touching edges do not count). */
function rectsOverlap(a: Rect, b: Rect): boolean {
  return a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
}

/** True when the box straddles the rectangle's border: it overlaps the rectangle but is neither wholly inside it nor wholly around it. */
function crossesBorder(box: Rect, r: Rect): boolean {
  if (!rectsOverlap(box, r)) return false;
  const inside = box.x >= r.x && box.y >= r.y && box.x + box.width <= r.x + r.width && box.y + box.height <= r.y + r.height;
  const around = r.x >= box.x && r.y >= box.y && r.x + r.width <= box.x + box.width && r.y + r.height <= box.y + box.height;
  return !inside && !around;
}

/** True when two polylines have segments on (nearly) the same line that overlap along it: they would read as one lane. */
function shareLane(a: readonly Point[], b: readonly Point[], tolerance: number): boolean {
  for (let i = 1; i < a.length; i++) {
    for (let j = 1; j < b.length; j++) {
      const aVertical = Math.abs(a[i].x - a[i - 1].x) < 0.5;
      const bVertical = Math.abs(b[j].x - b[j - 1].x) < 0.5;
      if (aVertical !== bVertical) continue;
      const [ac, bc] = aVertical ? [a[i].x, b[j].x] : [a[i].y, b[j].y];
      if (Math.abs(ac - bc) >= tolerance) continue;
      const [a1, a2] = (aVertical ? [a[i - 1].y, a[i].y] : [a[i - 1].x, a[i].x]).sort((p, q) => p - q);
      const [b1, b2] = (aVertical ? [b[j - 1].y, b[j].y] : [b[j - 1].x, b[j].x]).sort((p, q) => p - q);
      if (a1 < b2 && a2 > b1) return true;
    }
  }
  return false;
}

/** The pill's box in canvas units from its anchor, estimating 7 units per character. */
function pillBox(nodeX: number, nodeY: number, text: string, besideLine: boolean): Rect {
  const place = captionPlacement(NODE_HEIGHT, besideLine);
  const width = text.length * 7;
  const left = place.anchor === 'end' ? place.x - width : place.anchor === 'middle' ? place.x - width / 2 : place.x;
  return { x: nodeX + left, y: nodeY + place.y - 12, width, height: 16 };
}

describe.each(['horizontal', 'vertical'] as const)('For Each frame geometry, %s layout', (direction) => {
  const graph = rowsLoopGraph();
  const positions = computeLayout(graph, direction);
  const membership = deriveLoopMemberships(graph)[0];
  const words = loopWordsFor(graph, 'loop');
  const frame: FlowFrameData = { id: 'loop', variant: 'loop', ownerNodeId: 'loop', memberNodeIds: membership.memberIds, collapsed: false, header: { title: 'For each row', subtitle: 'rows' }, progress: { value: 3, max: 8, text: 'Row 4 of 8, 3 done, 0 failed' } };
  const rect = computeFrameBounds([frame], positions, direction).get('loop')!;
  const header: Rect = { x: rect.x, y: rect.y, width: rect.width, height: FRAME_HEADER_HEIGHT };
  const end = (id: string) => ({ position: positions.get(id)!, shape: 'rect' as const });
  const nodeBoxes = [...positions].map(([id, p]) => ({ id, box: { x: p.x, y: p.y, width: NODE_WIDTH, height: NODE_HEIGHT } }));

  /** The three For Each lines routed the way GraphCanvas routes them, each with its pill. */
  const entry = routeEdge({ from: end('loop'), to: end('a'), direction, via: entryViaFor(direction, positions.get('loop')!, positions.get('a')!, rect) });
  const back = routeEdge({ from: end('b'), to: end('loop'), direction, loop: true, loopClearance: loopBackClearanceFor(direction) });
  const exit = routeEdge({ from: end('loop'), to: end('end'), direction, bypass: { lane: exitLaneFor(direction, rect) } });
  const lines: { name: string; route: EdgeRoute; label: Rect }[] = [
    { name: 'entry', route: entry, label: edgeLabelBox(entry, words.each) },
    { name: 'back', route: back, label: edgeLabelBox(back, words.next) },
    { name: 'exit', route: exit, label: edgeLabelBox(exit, words.after) },
  ];
  /** Every other line of the graph (read -> loop, a -> b), which a pill must not sit on either. */
  const plain = [routeEdge({ from: end('read'), to: end('loop'), direction }), routeEdge({ from: end('a'), to: end('b'), direction })];

  it('puts the words on plain-word pills: Each row, Next row, After all rows', () => {
    expect([words.each, words.next, words.after]).toEqual(['Each row', 'Next row', 'After all rows']);
  });

  it('routes the line into the body below the header band', () => {
    expect(polylineHitsRect(entry.points, header)).toBe(false);
  });

  it('the old straight entry line crossed the header band in vertical layout (why the entry route exists)', () => {
    if (direction !== 'vertical') return;
    const straight = routeEdge({ from: end('loop'), to: end('a'), direction });
    expect(polylineHitsRect(straight.points, header)).toBe(true);
  });

  it('keeps no For Each line across the header band', () => {
    for (const { name, route } of lines) expect(polylineHitsRect(route.points, header), name).toBe(false);
  });

  it('never lets a label box touch a node, a frame edge or another label', () => {
    for (const { name, label } of lines) {
      for (const n of nodeBoxes) expect(rectsOverlap(label, n.box), `${name} label on node ${n.id}`).toBe(false);
      expect(crossesBorder(label, rect), `${name} label on the frame edge`).toBe(false);
      expect(rectsOverlap(label, header), `${name} label on the header band`).toBe(false);
    }
    for (let i = 0; i < lines.length; i++) {
      for (let j = i + 1; j < lines.length; j++) expect(rectsOverlap(lines[i].label, lines[j].label), `${lines[i].name} / ${lines[j].name}`).toBe(false);
    }
  });

  it('keeps every label box on the canvas (not left of or above the origin)', () => {
    for (const { name, label } of lines) {
      expect(label.x, name).toBeGreaterThanOrEqual(0);
      expect(label.y, name).toBeGreaterThanOrEqual(0);
    }
  });

  it('lets only its own line run under a pill', () => {
    for (const { name, label } of lines) {
      for (const other of [...lines.filter((l) => l.name !== name).map((l) => l.route), ...plain]) expect(polylineHitsRect(other.points, label), `${name} label crossed by another line`).toBe(false);
    }
  });

  it('does not run the entry and exit routes on a shared lane', () => {
    expect(shareLane(entry.points, exit.points, 30)).toBe(false);
  });

  it('keeps the loop-back clear of the frame and of the entry and exit lines', () => {
    expect(polylineHitsRect(back.points.slice(1, -1), rect)).toBe(false);
    expect(shareLane(back.points, entry.points, 30)).toBe(false);
    expect(shareLane(back.points, exit.points, 30)).toBe(false);
  });

  it('puts the done pill of every body step clear of every line in the graph', () => {
    const routes = [entry, back, exit, ...plain];
    for (const id of membership.memberIds) {
      const p = positions.get(id)!;
      const box = pillBox(p.x, p.y, '12 of 120 done', true);
      for (const route of routes) expect(polylineHitsRect(route.points, box)).toBe(false);
    }
  });

  it('enters the frame in the vertical layout only below the header band, on the right of the frame', () => {
    if (direction !== 'vertical') return;
    const crossings = entry.points.filter((p, i) => i > 0 && Math.abs(p.y - entry.points[i - 1].y) < 0.5 && p.y > header.y + header.height);
    expect(crossings.length).toBeGreaterThan(0);
  });

  describe('collapsed frame', () => {
    const collapsedFrame: FlowFrameData = { ...frame, collapsed: true, progress: undefined };
    const collapsedRect = computeFrameBounds([collapsedFrame], positions, direction).get('loop')!;
    const visible = nodeBoxes.filter((n) => n.id === 'read' || n.id === 'loop' || n.id === 'end');
    const lineOut = routeEdge({ from: end('loop'), to: end('end'), direction });
    const label = edgeLabelBox(lineOut, words.after);
    const owner = positions.get('loop')!;
    const caption = pillBox(owner.x, owner.y, '2 steps inside', true);

    it('is just the owner box, so the one visible line is the exit', () => {
      expect(collapsedRect).toEqual({ x: owner.x, y: owner.y, width: NODE_WIDTH, height: NODE_HEIGHT });
    });

    it('labels that line "After all rows" on a pill clear of every visible node', () => {
      for (const n of visible) expect(rectsOverlap(label, n.box), `label on node ${n.id}`).toBe(false);
      expect(label.x).toBeGreaterThanOrEqual(0);
      expect(label.y).toBeGreaterThanOrEqual(0);
    });

    it('keeps the "n steps inside" caption clear of the line and of the pill', () => {
      expect(polylineHitsRect(lineOut.points, caption)).toBe(false);
      expect(rectsOverlap(caption, label)).toBe(false);
    });

    it('the old centred caption sat on the line under a collapsed For Each in vertical layout (why it moves)', () => {
      if (direction !== 'vertical') return;
      expect(polylineHitsRect(lineOut.points, pillBox(owner.x, owner.y, '2 steps inside', false))).toBe(true);
    });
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
