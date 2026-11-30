// File: routing.ts
// Right-angle line routing for the flow canvas. ONE function, `routeEdge`, turns two nodes into a line:
// it picks the side each end uses, builds an orthogonal polyline (straight, one bend or two bends) and
// draws it with rounded corners, then reports the arrowhead aligned with the last segment and where a
// label can sit. Drawing a different style later (curved, say) means adding a sibling of `routeEdge`
// that returns the same `EdgeRoute`; nothing else in the package needs to change.
//
// Known limit (by design, for now): there is no obstacle avoidance. A line is routed from its two
// ports only, so it can pass behind a node that sits between them. Loops are the one special case:
// they are routed underneath the flow (or to its right, in vertical layout) so they do not cut across it.
//
// Fan-out and fan-in (pass B): the `trunk` option puts the cross-over run of lines that share one end (a fork's
// branches, the lines into a join) on one shared trunk, FAN_TRUNK_GAP from that end, so they split and merge
// at the same place; it mirrors for vertical layout because the run is measured along the flow axis.
//
// Pure geometry: no React, no DOM, no application names.

import { portPoint } from './shapes';
import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition, type Point, type PortSide, type Rect, type ShapeKind } from './types';

/** Radius of the rounded corners, in canvas units. */
export const CORNER_RADIUS = 10;
/** Length of the arrowhead along the line, in canvas units. */
export const ARROW_LENGTH = 9;
/** Half the width of the arrowhead base, in canvas units. */
export const ARROW_HALF_WIDTH = 4.5;
/** How far a line runs straight out of (or into) a node before it may turn, when it has to go around. */
const STUB_LENGTH = 24;
/** How far below (or beside) the nodes a loop-closing line runs. */
export const LOOP_CLEARANCE = 36;
/** Smallest empty gap between two nodes, along the flow, for the line to go straight out of one and into the other. */
const MIN_FORWARD_GAP = 1;
/** Coordinates closer than this count as the same line. */
const EPSILON = 0.5;
/** How far from the shared end a fan trunk runs (see {@link RouteOptions.trunk}), in canvas units. */
export const FAN_TRUNK_GAP = 24;

/** One end of an edge: where the node is and what outline it has. */
export interface RouteEnd {
  readonly position: NodePosition;
  readonly shape: ShapeKind;
}

/** Everything `routeEdge` needs. */
export interface RouteOptions {
  readonly from: RouteEnd;
  readonly to: RouteEnd;
  readonly direction: LayoutDirection;
  /** The edge closes a loop (points back against the flow): route it underneath instead of through the flow. */
  readonly loop?: boolean;
  /** Force the side the line leaves the source by (a host can use this for, say, a decision's corners). */
  readonly fromSide?: PortSide;
  /** Force the side the line enters the target by. */
  readonly toSide?: PortSide;
  /**
   * Fan-out or fan-in: put the line's one cross-over run on a shared trunk instead of the midpoint, so every line
   * that fans out of one node ('out': the trunk sits FAN_TRUNK_GAP past the source) or into one node ('in': the
   * trunk sits that far before the target) turns at the same place. Only applies to a Z-shaped line between two
   * facing ports; a straight line has no turn, and any other shape ignores it.
   */
  readonly trunk?: 'out' | 'in';
  /** Corner radius; defaults to {@link CORNER_RADIUS}. */
  readonly cornerRadius?: number;
  /** Points on this line's horizontal segments where it hops over a crossing vertical line (see `findHops`). */
  readonly hops?: readonly Point[];
  /**
   * Route the line AROUND an area between its two ends instead of through it (a For Each's exit line, which must not cut through
   * the frame and its body). `lane` is where the line runs across the flow: a y coordinate in horizontal layout (the line leaves the
   * top of the source, runs along the lane and drops into the top of the target) or an x coordinate in vertical layout (out of the
   * right of the source, down the lane and back into the right of the target). The lane never sits closer to the nodes than a short stub.
   */
  readonly bypass?: { readonly lane: number };
  /** How far a loop-closing line runs from the nodes; defaults to {@link LOOP_CLEARANCE}. A host raises it so the line's label pill fits between the line and a frame. */
  readonly loopClearance?: number;
  /**
   * Route the line through explicit corner points instead of choosing a shape: out of the source's `fromSide`, through `points`, into the
   * target's `toSide`. A host uses it for a For Each's line into its body, which must enter the frame below the header band.
   * `labelSegment` is the index (after simplification, 0 = the first run) of the run that carries the label.
   */
  readonly via?: { readonly points: readonly Point[]; readonly fromSide: PortSide; readonly toSide: PortSide; readonly labelSegment?: number };
  /**
   * Boxes the line must not pass through (every other node, and the captions kept clear around nodes). An ordinary line that would cross
   * one is re-routed: its cross-over run slides to a free place, or it detours along a free lane. Loops, bypass and via lines ignore it.
   */
  readonly obstacles?: readonly Rect[];
  /**
   * Join a shared lane (see bundles.ts): the line leaves the source by the lane's side, runs to the lane, and the 'trunk' continues along the
   * lane into the target, while a 'stub' stops on the lane (no arrowhead), so several lines into one target enter it once. `lane` is an x
   * coordinate in vertical layout (lines leave by the right side) or a y coordinate in horizontal layout (lines leave by the bottom).
   */
  readonly bundle?: { readonly lane: number; readonly role: 'trunk' | 'stub' };
}

/** Space kept between a line and a box it must pass, in canvas units. */
const OBSTACLE_PAD = 6;

/** True when the straight (axis-aligned) segment a-b passes through `box` grown by `pad`. */
export function segmentHitsRect(a: Point, b: Point, box: Rect, pad: number = OBSTACLE_PAD): boolean {
  const minX = Math.min(a.x, b.x);
  const maxX = Math.max(a.x, b.x);
  const minY = Math.min(a.y, b.y);
  const maxY = Math.max(a.y, b.y);
  return maxX > box.x - pad && minX < box.x + box.width + pad && maxY > box.y - pad && minY < box.y + box.height + pad;
}

/** True when no segment of the polyline passes through any obstacle. */
function pathClear(points: readonly Point[], obstacles: readonly Rect[]): boolean {
  for (let i = 0; i < points.length - 1; i += 1) {
    for (const box of obstacles) if (segmentHitsRect(points[i], points[i + 1], box)) return false;
  }
  return true;
}

/** Swaps x and y of a point (so vertical-flow geometry can reuse horizontal-flow code). */
function swapPoint(p: Point): Point {
  return { x: p.y, y: p.x };
}

/** Swaps x and y of a rectangle. */
function swapRect(r: Rect): Rect {
  return { x: r.y, y: r.x, width: r.height, height: r.width };
}

/**
 * Finds another path for a line that leaves by a horizontal side and enters by a vertical one (or the reverse) when its single bend would run through a box.
 * @param raw The ordinary polyline.
 * @param side1 Side the line leaves the source by.
 * @param side2 Side the line enters the target by.
 * @param obstacles The boxes to avoid.
 * @returns A clear polyline, or the ordinary one when none was found.
 * @remarks Steps: turn the problem on its side when the line leaves vertically, so it always leaves horizontally and enters vertically; leave by a stub (longer and longer), drop or climb to a run one stub short of the target, and enter it from there; take the first such path that is clear.
 */
function rerouteCorner(raw: readonly Point[], side1: PortSide, side2: PortSide, obstacles: readonly Rect[]): Point[] {
  const turn = !isHorizontalSide(side1);
  const pts = (turn ? raw.map(swapPoint) : [...raw]) as Point[];
  const boxes = turn ? obstacles.map(swapRect) : [...obstacles];
  const out = outward(side1);
  const into = outward(side2);
  const sx = turn ? out.y : out.x;
  const ty = turn ? -into.x : -into.y;
  const p1 = pts[0];
  const p2 = pts[pts.length - 1];
  for (const entry of [STUB_LENGTH, 18, 14, 12]) {
    const ly = p2.y - ty * entry;
    for (let k = 1; k <= 12; k += 1) {
      const x1 = p1.x + sx * STUB_LENGTH * k;
      const path = [p1, { x: x1, y: p1.y }, { x: x1, y: ly }, { x: p2.x, y: ly }, p2];
      if (pathClear(path, boxes)) return turn ? path.map(swapPoint) : path;
    }
  }
  return [...raw];
}

/**
 * Finds another path between two facing ports when the ordinary one crosses a box.
 * @param raw The ordinary polyline.
 * @param side1 Side the line leaves the source by.
 * @param side2 Side the line enters the target by.
 * @param obstacles The boxes to avoid.
 * @returns A clear polyline, or the ordinary one when none was found (or the ports do not face each other).
 * @remarks
 * Steps:
 * 1. Only lines between two facing sides on one axis are handled; vertical-flow lines are turned on their side so one routine serves both.
 * 2. Not level: slide the cross-over run (the middle bend) across the gap, nearest to the middle first, to the first place where all three runs are clear.
 * 3. Otherwise (level, or no clear slide): leave by a short stub, run along a free lane above or below the boxes in the way (nearest to the ends first) and come back to enter by a short stub.
 */
function rerouteAround(raw: readonly Point[], side1: PortSide, side2: PortSide, obstacles: readonly Rect[]): Point[] {
  const horizontal = isHorizontalSide(side1) && isHorizontalSide(side2);
  const vertical = !isHorizontalSide(side1) && !isHorizontalSide(side2);
  if (!horizontal && !vertical) return rerouteCorner(raw, side1, side2, obstacles);
  const turn = vertical;
  const pts = (turn ? raw.map(swapPoint) : [...raw]) as Point[];
  const boxes = turn ? obstacles.map(swapRect) : [...obstacles];
  const p1 = pts[0];
  const p2 = pts[pts.length - 1];
  const dir = p2.x >= p1.x ? 1 : -1;
  const result = (path: Point[]): Point[] => (turn ? path.map(swapPoint) : path);
  const lo = Math.min(p1.x, p2.x);
  const hi = Math.max(p1.x, p2.x);
  if (Math.abs(p1.y - p2.y) >= EPSILON && hi - lo > STUB_LENGTH * 2) {
    const mid = (p1.x + p2.x) / 2;
    const slides: number[] = [];
    for (let x = lo + STUB_LENGTH; x <= hi - STUB_LENGTH; x += 8) slides.push(x);
    slides.sort((a, b) => Math.abs(a - mid) - Math.abs(b - mid));
    for (const mx of slides) {
      const path = [p1, { x: mx, y: p1.y }, { x: mx, y: p2.y }, p2];
      if (pathClear(path, boxes)) return result(path);
    }
  }
  const x1 = p1.x + dir * STUB_LENGTH;
  const x2 = p2.x - dir * STUB_LENGTH;
  const inWay = boxes.filter((b) => b.x + b.width > lo - OBSTACLE_PAD && b.x < hi + OBSTACLE_PAD);
  const lanes = new Set<number>();
  for (const b of inWay) {
    lanes.add(b.y - OBSTACLE_PAD - 8);
    lanes.add(b.y + b.height + OBSTACLE_PAD + 8);
  }
  const ordered = [...lanes].sort((a, b) => Math.abs(a - p1.y) + Math.abs(a - p2.y) - (Math.abs(b - p1.y) + Math.abs(b - p2.y)));
  for (const ly of ordered) {
    const path = [p1, { x: x1, y: p1.y }, { x: x1, y: ly }, { x: x2, y: ly }, { x: x2, y: p2.y }, p2];
    if (pathClear(path, boxes)) return result(path);
  }
  return [...raw];
}

/**
 * The lane points of a bundled line.
 * @param from Source end.
 * @param to Target end.
 * @param direction Which way the flow reads.
 * @param bundle The lane and the line's role.
 * @returns Corner points, the sides used, and whether the arrowhead shows.
 * @remarks Steps: vertical layout leaves by the right side, runs to the lane's x and (trunk) down the lane into the target's right side; horizontal layout does the same with the bottom sides and the lane's y. A stub stops on the lane.
 */
function bundlePoints(from: RouteEnd, to: RouteEnd, direction: LayoutDirection, bundle: { readonly lane: number; readonly role: 'trunk' | 'stub' }): { points: Point[]; fromSide: PortSide; toSide: PortSide; arrow: boolean } {
  const side: PortSide = direction === 'vertical' ? 'right' : 'bottom';
  const p1 = portPoint(from.position, from.shape, side);
  const p2 = portPoint(to.position, to.shape, side);
  const a: Point = direction === 'vertical' ? { x: bundle.lane, y: p1.y } : { x: p1.x, y: bundle.lane };
  if (bundle.role === 'stub') return { points: [p1, a], fromSide: side, toSide: side, arrow: false };
  const b: Point = direction === 'vertical' ? { x: bundle.lane, y: p2.y } : { x: p2.x, y: bundle.lane };
  return { points: [p1, a, b, p2], fromSide: side, toSide: side, arrow: true };
}

/** The arrowhead: drawn as a small filled triangle, so it can be tested and coloured without SVG markers. */
export interface Arrowhead {
  /** The point of the arrow, on the target node's outline. */
  readonly tip: Point;
  /** Unit vector the last segment travels in; the arrow points that way. */
  readonly direction: Point;
  /** The same direction as an angle in degrees (0 = pointing right, 90 = pointing down). */
  readonly angle: number;
  /** The triangle as an SVG `points` string. */
  readonly points: string;
}

/** A routed line. */
export interface EdgeRoute {
  readonly fromSide: PortSide;
  readonly toSide: PortSide;
  /** The corners of the polyline, start to end, with no duplicate or collinear points. */
  readonly points: readonly Point[];
  /** The SVG path with rounded corners; it stops short of the tip so a dashed line does not run under the arrowhead. */
  readonly path: string;
  readonly arrow: Arrowhead;
  /** False for a bundle stub, which ends on a shared lane instead of at its target, so it draws no arrowhead. */
  readonly arrowVisible: boolean;
  /** The middle of the longest segment: the default place for a label. */
  readonly labelPoint: Point;
  /** True when the label's segment is horizontal (the label sits above it); false when it is vertical (the label sits beside it). */
  readonly labelHorizontal: boolean;
  /** A point just along the first segment, for a label that belongs near the source. */
  readonly sourceLabelPoint: Point;
  /** True when the first segment is horizontal. */
  readonly sourceLabelHorizontal: boolean;
}

/** The unit vector pointing out of a node through the given side. */
function outward(side: PortSide): Point {
  switch (side) {
    case 'left':
      return { x: -1, y: 0 };
    case 'right':
      return { x: 1, y: 0 };
    case 'top':
      return { x: 0, y: -1 };
    default:
      return { x: 0, y: 1 };
  }
}

/** True when the side is on the left or right of a node (a horizontal exit). */
function isHorizontalSide(side: PortSide): boolean {
  return side === 'left' || side === 'right';
}

/** Rounds to two decimals and drops a trailing `.00`, so paths stay short and tests can compare text. */
function fmt(n: number): string {
  return String(Math.round(n * 100) / 100);
}

/**
 * Chooses the side a line leaves the source by and the side it enters the target by, from where the
 * two nodes sit. This is what makes lines leave from the side that faces the flow.
 *
 * Steps:
 * 1. Horizontal layout: if the target starts to the right of the source with a clear gap, go out right and in left.
 * 2. Otherwise (the target is above, below or behind), go out the bottom and in the top when the target is lower, or the reverse when it is higher.
 * 3. Vertical layout is the same with the axes swapped: out bottom and in top when the target is below with a clear gap, else out right and in left (or the reverse).
 */
export function choosePorts(from: NodePosition, to: NodePosition, direction: LayoutDirection): { fromSide: PortSide; toSide: PortSide } {
  if (direction === 'horizontal') {
    if (to.x - (from.x + NODE_WIDTH) >= MIN_FORWARD_GAP) return { fromSide: 'right', toSide: 'left' };
    return to.y + NODE_HEIGHT / 2 >= from.y + NODE_HEIGHT / 2 ? { fromSide: 'bottom', toSide: 'top' } : { fromSide: 'top', toSide: 'bottom' };
  }
  if (to.y - (from.y + NODE_HEIGHT) >= MIN_FORWARD_GAP) return { fromSide: 'bottom', toSide: 'top' };
  return to.x + NODE_WIDTH / 2 >= from.x + NODE_WIDTH / 2 ? { fromSide: 'right', toSide: 'left' } : { fromSide: 'left', toSide: 'right' };
}

/**
 * Where a fan trunk runs along the flow axis, between a source coordinate and a target coordinate.
 *
 * Steps:
 * 1. 'out': FAN_TRUNK_GAP from the source toward the target. 'in': FAN_TRUNK_GAP from the target back toward the source.
 * 2. When the two ends are closer than twice the gap, use the midpoint so the trunk never passes an end.
 * Vertical layout is the same call with the y coordinates.
 */
export function trunkCoordinate(from: number, to: number, end: 'out' | 'in'): number {
  const span = to - from;
  if (Math.abs(span) < FAN_TRUNK_GAP * 2) return (from + to) / 2;
  const sign = span > 0 ? 1 : -1;
  return end === 'out' ? from + sign * FAN_TRUNK_GAP : to - sign * FAN_TRUNK_GAP;
}

/** Removes repeated points and points that sit on a straight run, so a "bend" is always a real bend. */
function simplify(points: readonly Point[]): Point[] {
  const distinct: Point[] = [];
  for (const p of points) {
    const last = distinct[distinct.length - 1];
    if (!last || Math.abs(last.x - p.x) > 0.01 || Math.abs(last.y - p.y) > 0.01) distinct.push(p);
  }
  const result: Point[] = [];
  distinct.forEach((p, i) => {
    const prev = result[result.length - 1];
    const next = distinct[i + 1];
    if (prev && next) {
      const sameX = Math.abs(prev.x - p.x) < 0.01 && Math.abs(p.x - next.x) < 0.01;
      const sameY = Math.abs(prev.y - p.y) < 0.01 && Math.abs(p.y - next.y) < 0.01;
      if (sameX || sameY) return;
    }
    result.push(p);
  });
  return result;
}

/**
 * Builds the orthogonal polyline between two ports for an ordinary (non-loop) line.
 *
 * Steps:
 * 1. Both ends horizontal sides, facing each other: straight when level, else a Z with the vertical run at the midpoint (two bends).
 * 2. Both ends vertical sides, facing each other: the same, with the axes swapped.
 * 3. One horizontal and one vertical end: one bend, at the corner the two lines share, when both lines point toward it.
 * 4. Anything else (a forced side that points away): leave the source by a short straight stub, arrive by a short stub, and join the two stubs with a right angle.
 * A `trunk` ('out' or 'in') moves the cross-over run in steps 1 and 2 from the midpoint to the shared trunk (see `trunkCoordinate`).
 */
function orthogonalPoints(p1: Point, side1: PortSide, p2: Point, side2: PortSide, trunk?: 'out' | 'in'): Point[] {
  const d1 = outward(side1);
  const travelIn: Point = { x: -outward(side2).x, y: -outward(side2).y };
  const dx = p2.x - p1.x;
  const dy = p2.y - p1.y;

  if (isHorizontalSide(side1) && isHorizontalSide(side2)) {
    if (d1.x === travelIn.x && dx * d1.x > 0) {
      if (Math.abs(dy) < EPSILON) return [p1, p2];
      const mx = trunk ? trunkCoordinate(p1.x, p2.x, trunk) : (p1.x + p2.x) / 2;
      return [p1, { x: mx, y: p1.y }, { x: mx, y: p2.y }, p2];
    }
  } else if (!isHorizontalSide(side1) && !isHorizontalSide(side2)) {
    if (d1.y === travelIn.y && dy * d1.y > 0) {
      if (Math.abs(dx) < EPSILON) return [p1, p2];
      const my = trunk ? trunkCoordinate(p1.y, p2.y, trunk) : (p1.y + p2.y) / 2;
      return [p1, { x: p1.x, y: my }, { x: p2.x, y: my }, p2];
    }
  } else if (isHorizontalSide(side1)) {
    if (dx * d1.x > 0 && dy * travelIn.y > 0) return [p1, { x: p2.x, y: p1.y }, p2];
  } else if (dy * d1.y > 0 && dx * travelIn.x > 0) {
    return [p1, { x: p1.x, y: p2.y }, p2];
  }

  const a: Point = { x: p1.x + d1.x * STUB_LENGTH, y: p1.y + d1.y * STUB_LENGTH };
  const b: Point = { x: p2.x - travelIn.x * STUB_LENGTH, y: p2.y - travelIn.y * STUB_LENGTH };
  const joint: Point = isHorizontalSide(side1) ? { x: a.x, y: b.y } : { x: b.x, y: a.y };
  return [p1, a, joint, b, p2];
}

/**
 * Builds the polyline for a loop-closing line: underneath the flow (to its right in vertical layout),
 * or straight when the two nodes share a column (row) with a clear gap between them.
 *
 * Steps:
 * 1. Horizontal layout, same column and a clear vertical gap: go straight between the facing sides.
 * 2. Horizontal layout otherwise: out the source's bottom, down to LOOP_CLEARANCE below the lower of the two, along, and up into the target's bottom.
 * 3. Vertical layout: the same with the axes swapped, out the LEFT sides and along to the left of both (owner, 2026-11-25:
 *    branches fan out to the right, so the left lane is free and the loop no longer crosses a Yes line).
 */
function loopPoints(from: RouteEnd, to: RouteEnd, direction: LayoutDirection, clearance: number = LOOP_CLEARANCE): { points: Point[]; fromSide: PortSide; toSide: PortSide } {
  const fromCentre = { x: from.position.x + NODE_WIDTH / 2, y: from.position.y + NODE_HEIGHT / 2 };
  const toCentre = { x: to.position.x + NODE_WIDTH / 2, y: to.position.y + NODE_HEIGHT / 2 };

  if (direction === 'horizontal') {
    if (Math.abs(fromCentre.x - toCentre.x) < EPSILON) {
      const toIsAbove = to.position.y + NODE_HEIGHT <= from.position.y - MIN_FORWARD_GAP;
      const toIsBelow = to.position.y >= from.position.y + NODE_HEIGHT + MIN_FORWARD_GAP;
      if (toIsAbove) return { points: [portPoint(from.position, from.shape, 'top'), portPoint(to.position, to.shape, 'bottom')], fromSide: 'top', toSide: 'bottom' };
      if (toIsBelow) return { points: [portPoint(from.position, from.shape, 'bottom'), portPoint(to.position, to.shape, 'top')], fromSide: 'bottom', toSide: 'top' };
    }
    const p1 = portPoint(from.position, from.shape, 'bottom');
    const p2 = portPoint(to.position, to.shape, 'bottom');
    const ly = Math.max(p1.y, p2.y) + clearance;
    return { points: [p1, { x: p1.x, y: ly }, { x: p2.x, y: ly }, p2], fromSide: 'bottom', toSide: 'bottom' };
  }

  if (Math.abs(fromCentre.y - toCentre.y) < EPSILON) {
    const toIsLeft = to.position.x + NODE_WIDTH <= from.position.x - MIN_FORWARD_GAP;
    const toIsRight = to.position.x >= from.position.x + NODE_WIDTH + MIN_FORWARD_GAP;
    if (toIsLeft) return { points: [portPoint(from.position, from.shape, 'left'), portPoint(to.position, to.shape, 'right')], fromSide: 'left', toSide: 'right' };
    if (toIsRight) return { points: [portPoint(from.position, from.shape, 'right'), portPoint(to.position, to.shape, 'left')], fromSide: 'right', toSide: 'left' };
  }
  const p1 = portPoint(from.position, from.shape, 'left');
  const p2 = portPoint(to.position, to.shape, 'left');
  const lx = Math.min(p1.x, p2.x) - clearance;
  return { points: [p1, { x: lx, y: p1.y }, { x: lx, y: p2.y }, p2], fromSide: 'left', toSide: 'left' };
}

/**
 * Builds the polyline for a bypass line: around an area, along a lane clear of it.
 *
 * Steps:
 * 1. Horizontal layout: out the source's top, up to the lane (never closer than a stub above the higher node), along, and down into the target's top.
 * 2. Vertical layout: the same with the axes swapped, out the right sides and along a lane to the right (never closer than a stub beyond the further node).
 */
function bypassPoints(from: RouteEnd, to: RouteEnd, direction: LayoutDirection, lane: number): { points: Point[]; fromSide: PortSide; toSide: PortSide } {
  if (direction === 'horizontal') {
    const p1 = portPoint(from.position, from.shape, 'top');
    const p2 = portPoint(to.position, to.shape, 'top');
    const ly = Math.min(lane, Math.min(p1.y, p2.y) - STUB_LENGTH);
    return { points: [p1, { x: p1.x, y: ly }, { x: p2.x, y: ly }, p2], fromSide: 'top', toSide: 'top' };
  }
  const p1 = portPoint(from.position, from.shape, 'right');
  // A target well below the source (the step after a loop, below its frame) is entered by its top, from a run one stub above it, so the line never
  // comes back up beside the target or across the frame; anything else keeps the old right-to-right return.
  if (to.position.y >= from.position.y + NODE_HEIGHT + STUB_LENGTH * 3) {
    const top = portPoint(to.position, to.shape, 'top');
    const lane2 = Math.max(lane, p1.x + STUB_LENGTH);
    const turn = top.y - STUB_LENGTH;
    return { points: [p1, { x: lane2, y: p1.y }, { x: lane2, y: turn }, { x: top.x, y: turn }, top], fromSide: 'right', toSide: 'top' };
  }
  const p2 = portPoint(to.position, to.shape, 'right');
  const lx = Math.max(lane, Math.max(p1.x, p2.x) + STUB_LENGTH);
  return { points: [p1, { x: lx, y: p1.y }, { x: lx, y: p2.y }, p2], fromSide: 'right', toSide: 'right' };
}

/** Radius of the small semicircle a horizontal line draws where it crosses a vertical one (Visio-style line jump). */
export const HOP_RADIUS = 5;

/**
 * Finds where a line should hop: every point where one of its horizontal segments crosses a vertical segment of another line.
 *
 * Steps:
 * 1. Only horizontal segments hop (the Visio convention), so two crossing lines draw one hop, not two.
 * 2. A crossing counts only when it is clear of both segments' ends (corner radius plus hop radius on the hopping line,
 *    a couple of pixels on the other), so lines that merely meet at a shared trunk or port draw no hop.
 */
export function findHops(own: readonly Point[], others: readonly (readonly Point[])[]): Point[] {
  const hops: Point[] = [];
  const margin = CORNER_RADIUS + HOP_RADIUS;
  for (let i = 0; i < own.length - 1; i += 1) {
    const a = own[i];
    const b = own[i + 1];
    if (Math.abs(a.y - b.y) >= EPSILON) continue;
    const minX = Math.min(a.x, b.x) + margin;
    const maxX = Math.max(a.x, b.x) - margin;
    for (const other of others) {
      for (let j = 0; j < other.length - 1; j += 1) {
        const c = other[j];
        const d = other[j + 1];
        if (Math.abs(c.x - d.x) >= EPSILON) continue;
        const inX = c.x > minX && c.x < maxX;
        const inY = a.y > Math.min(c.y, d.y) + 2 && a.y < Math.max(c.y, d.y) - 2;
        if (inX && inY && !hops.some((h) => Math.abs(h.x - c.x) < HOP_RADIUS * 2 && Math.abs(h.y - a.y) < EPSILON)) hops.push({ x: c.x, y: a.y });
      }
    }
  }
  return hops;
}

/**
 * A straight run from `from` to `to`, with a small upward semicircle at every hop that lies on it.
 *
 * Steps:
 * 1. A vertical run, or one with no hop on it, is a plain line.
 * 2. Otherwise visit the hops in travel order and draw line, arc over the crossing, line.
 */
function straightRun(from: Point, to: Point, hops: readonly Point[]): string {
  if (Math.abs(from.y - to.y) >= EPSILON || hops.length === 0) return ` L ${fmt(to.x)} ${fmt(to.y)}`;
  const sign = to.x >= from.x ? 1 : -1;
  const on = hops
    .filter((h) => Math.abs(h.y - from.y) < EPSILON && (h.x - from.x) * sign > HOP_RADIUS && (to.x - h.x) * sign > HOP_RADIUS)
    .sort((h1, h2) => (h1.x - h2.x) * sign);
  let d = '';
  for (const h of on) {
    d += ` L ${fmt(h.x - sign * HOP_RADIUS)} ${fmt(from.y)} A ${HOP_RADIUS} ${HOP_RADIUS} 0 0 ${sign > 0 ? 1 : 0} ${fmt(h.x + sign * HOP_RADIUS)} ${fmt(from.y)}`;
  }
  return d + ` L ${fmt(to.x)} ${fmt(to.y)}`;
}

/**
 * Draws a polyline with rounded corners as an SVG path.
 *
 * Steps:
 * 1. Start at the first point.
 * 2. For each inner corner, run a straight line to `radius` before the corner (less on a short segment, never more than half of it), then a quadratic curve through the corner to `radius` after it.
 * 3. Finish with a straight line to the last point.
 */
export function roundedPath(points: readonly Point[], radius: number = CORNER_RADIUS, hops: readonly Point[] = []): string {
  if (points.length === 0) return '';
  let d = `M ${fmt(points[0].x)} ${fmt(points[0].y)}`;
  let current = points[0];
  for (let i = 1; i < points.length - 1; i += 1) {
    const prev = points[i - 1];
    const corner = points[i];
    const next = points[i + 1];
    const inLength = Math.hypot(corner.x - prev.x, corner.y - prev.y);
    const outLength = Math.hypot(next.x - corner.x, next.y - corner.y);
    const r = Math.min(radius, inLength / 2, outLength / 2);
    const before = { x: corner.x - ((corner.x - prev.x) / inLength) * r, y: corner.y - ((corner.y - prev.y) / inLength) * r };
    const after = { x: corner.x + ((next.x - corner.x) / outLength) * r, y: corner.y + ((next.y - corner.y) / outLength) * r };
    d += straightRun(current, before, hops) + ` Q ${fmt(corner.x)} ${fmt(corner.y)} ${fmt(after.x)} ${fmt(after.y)}`;
    current = after;
  }
  if (points.length > 1) {
    const last = points[points.length - 1];
    d += straightRun(current, last, hops);
  }
  return d;
}

/**
 * Builds the arrowhead for a polyline: a triangle whose tip is the last point and whose axis is the last segment.
 *
 * Steps:
 * 1. Take the unit direction of the last segment (right if the line has no length).
 * 2. Put the base `ARROW_LENGTH` behind the tip and spread it `ARROW_HALF_WIDTH` either side, at a right angle to that direction.
 */
export function arrowheadFor(points: readonly Point[]): Arrowhead {
  const tip = points[points.length - 1];
  const prev = points.length > 1 ? points[points.length - 2] : { x: tip.x - 1, y: tip.y };
  const length = Math.hypot(tip.x - prev.x, tip.y - prev.y) || 1;
  const direction = { x: (tip.x - prev.x) / length, y: (tip.y - prev.y) / length };
  const base = { x: tip.x - direction.x * ARROW_LENGTH, y: tip.y - direction.y * ARROW_LENGTH };
  const left = { x: base.x - direction.y * ARROW_HALF_WIDTH, y: base.y + direction.x * ARROW_HALF_WIDTH };
  const right = { x: base.x + direction.y * ARROW_HALF_WIDTH, y: base.y - direction.x * ARROW_HALF_WIDTH };
  return {
    tip,
    direction,
    angle: (Math.atan2(direction.y, direction.x) * 180) / Math.PI,
    points: `${fmt(tip.x)},${fmt(tip.y)} ${fmt(left.x)},${fmt(left.y)} ${fmt(right.x)},${fmt(right.y)}`,
  };
}

/** Height of a label pill, in canvas units. */
export const LABEL_PILL_HEIGHT = 18;
/** Estimated width of one label character at the label font size (12px), in canvas units. */
export const LABEL_CHAR_WIDTH = 6.6;
/** Padding either side of the text inside a label pill, in canvas units. */
export const LABEL_PILL_PADDING = 8;
/** Gap between a line and a pill that sits beside it, in canvas units. */
export const LABEL_BESIDE_GAP = 8;

/**
 * The box of an edge's label pill, so the drawing and a test agree on where the label is.
 * @param route The routed line.
 * @param text The label text.
 * @param options `atSource` puts the label near the source instead of mid-run; `side` puts the pill beside the run ('before' = above a horizontal run or left of a vertical one, 'after' = below or right) instead of centred on it.
 * @returns The pill rectangle.
 * @remarks Steps: take the run's label point; size the pill from the text length; centre it on the point, or move it to the chosen side of the run by a small gap.
 */
export function edgeLabelBox(route: EdgeRoute, text: string, options: { readonly atSource?: boolean; readonly side?: 'before' | 'after' } = {}): Rect {
  const point = options.atSource ? route.sourceLabelPoint : route.labelPoint;
  const horizontal = options.atSource ? route.sourceLabelHorizontal : route.labelHorizontal;
  const width = text.length * LABEL_CHAR_WIDTH + 2 * LABEL_PILL_PADDING;
  const height = LABEL_PILL_HEIGHT;
  if (!options.side) return { x: point.x - width / 2, y: point.y - height / 2, width, height };
  if (horizontal) return { x: point.x - width / 2, y: options.side === 'before' ? point.y - LABEL_BESIDE_GAP - height : point.y + LABEL_BESIDE_GAP, width, height };
  return { x: options.side === 'before' ? point.x - LABEL_BESIDE_GAP - width : point.x + LABEL_BESIDE_GAP, y: point.y - height / 2, width, height };
}

/**
 * Routes one edge between two nodes with right angles and rounded corners. This is the package's only
 * line-routing entry point.
 *
 * Steps:
 * 1. A loop-closing edge is routed by `loopPoints` (underneath the flow). Any other edge picks its sides with `choosePorts`, unless the caller forced them, and is routed by `orthogonalPoints`.
 * 2. Simplify the polyline so every inner point is a real bend.
 * 3. Build the arrowhead from the last segment, and draw the path with rounded corners, ending the stroke at the arrow base when the last segment is long enough to hold the arrow.
 * 4. Report label spots: the middle of the longest segment, and a spot just along the first segment.
 */
export function routeEdge(options: RouteOptions): EdgeRoute {
  const { from, to, direction, loop = false, cornerRadius = CORNER_RADIUS } = options;
  let fromSide: PortSide;
  let toSide: PortSide;
  let raw: Point[];
  let arrowVisible = true;
  if (options.bundle && !loop && !options.via && !options.bypass) {
    const lane = bundlePoints(from, to, direction, options.bundle);
    raw = lane.points;
    fromSide = lane.fromSide;
    toSide = lane.toSide;
    arrowVisible = lane.arrow;
  } else if (options.via && !loop) {
    fromSide = options.via.fromSide;
    toSide = options.via.toSide;
    raw = [portPoint(from.position, from.shape, fromSide), ...options.via.points, portPoint(to.position, to.shape, toSide)];
  } else if (options.bypass && !loop) {
    const around = bypassPoints(from, to, direction, options.bypass.lane);
    raw = around.points;
    fromSide = around.fromSide;
    toSide = around.toSide;
  } else if (loop) {
    const looped = loopPoints(from, to, direction, options.loopClearance);
    raw = looped.points;
    fromSide = looped.fromSide;
    toSide = looped.toSide;
  } else {
    const chosen = choosePorts(from.position, to.position, direction);
    fromSide = options.fromSide ?? chosen.fromSide;
    toSide = options.toSide ?? chosen.toSide;
    raw = orthogonalPoints(portPoint(from.position, from.shape, fromSide), fromSide, portPoint(to.position, to.shape, toSide), toSide, options.trunk);
    if (options.obstacles && options.obstacles.length > 0 && !pathClear(simplify(raw), options.obstacles)) raw = rerouteAround(simplify(raw), fromSide, toSide, options.obstacles);
  }
  const points = simplify(raw);
  const arrow = arrowheadFor(points);

  const strokePoints = points.slice();
  if (strokePoints.length > 1 && arrowVisible) {
    const last = strokePoints[strokePoints.length - 1];
    const prev = strokePoints[strokePoints.length - 2];
    const length = Math.hypot(last.x - prev.x, last.y - prev.y);
    if (length > ARROW_LENGTH * 1.5) {
      strokePoints[strokePoints.length - 1] = { x: last.x - arrow.direction.x * ARROW_LENGTH, y: last.y - arrow.direction.y * ARROW_LENGTH };
    }
  }

  let longest = 0;
  let longestLength = -1;
  for (let i = 0; i < points.length - 1; i += 1) {
    const length = Math.hypot(points[i + 1].x - points[i].x, points[i + 1].y - points[i].y);
    if (length > longestLength + 0.01) {
      longestLength = length;
      longest = i;
    }
  }
  // A host may name the run that carries the label (a For Each's entry line puts it on the short drop out of the For Each).
  const named = options.via?.labelSegment;
  if (named !== undefined && named >= 0 && named < points.length - 1) longest = named;
  const a = points[longest];
  const b = points[Math.min(longest + 1, points.length - 1)];
  const first = points[0];
  const second = points[Math.min(1, points.length - 1)];
  const firstLength = Math.hypot(second.x - first.x, second.y - first.y) || 1;
  const along = Math.min(18, firstLength / 2);

  return {
    fromSide,
    toSide,
    points,
    path: roundedPath(strokePoints, cornerRadius, options.hops ?? []),
    arrow,
    arrowVisible,
    labelPoint: { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 },
    labelHorizontal: Math.abs(a.y - b.y) < EPSILON,
    sourceLabelPoint: { x: first.x + ((second.x - first.x) / firstLength) * along, y: first.y + ((second.y - first.y) / firstLength) * along },
    sourceLabelHorizontal: Math.abs(first.y - second.y) < EPSILON,
  };
}
