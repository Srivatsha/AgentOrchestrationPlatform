// File: nodeBoundary.ts
// Computes where a straight line from one node toward another actually crosses the FIRST node's
// own visible shape boundary - fixing a real reported bug: EdgeLine previously always drew to the
// full NODE_WIDTH x NODE_HEIGHT bounding-box edge regardless of the node's real rendered shape, so
// every circular "control" node (whose circle, per NodeShape.tsx, is inset well inside that box to
// look properly round rather than stretched) left a large visible gap between the circle's real
// edge and where the arrow actually started/ended - most obvious on the Start/End node every graph
// has. A diamond's points happen to touch its bounding box exactly on the horizontal midline, which
// is why this was never noticed for decision nodes or for perfectly horizontal edges between two
// rectangles - but any edge at a real angle (e.g. a decision's branch to a node in a different row)
// had the exact same flaw, just less visually obvious.
//
// Each shape's boundary formula below must stay numerically consistent with how NodeShape.tsx
// actually draws that shape (same NODE_WIDTH/NODE_HEIGHT, same circle radius) - these are not an
// independent approximation, they describe the literal geometry already on screen.

import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import { isTerminalDefinition } from '../../domain/nodeTypes/terminalNodeType';
import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition } from './layout';

/** A plain 2D point in the same SVG user-space coordinates NodePosition uses. */
export interface Point {
  readonly x: number;
  readonly y: number;
}

/** The three shapes NodeShape.tsx actually draws, by category. */
export type NodeShapeKind = 'circle' | 'diamond' | 'rect';

/** Maps a node type to the shape NodeShape.tsx renders for it - mirrors that file's own isDecision/isTerminal/isTaskCard branching exactly. The circle is the terminal type only (the 'control' category is wider: fork, join, for-each and call-workflow are rectangles). */
export function shapeKindOf(definition: Pick<INodeTypeDefinition, 'typeId' | 'category'> | undefined): NodeShapeKind {
  if (definition?.category === 'decision') return 'diamond';
  if (isTerminalDefinition(definition)) return 'circle';
  return 'rect';
}

/** The node's true geometric center, regardless of shape - every boundary formula below measures outward from this point. */
export function nodeCenter(position: NodePosition): Point {
  return { x: position.x + NODE_WIDTH / 2, y: position.y + NODE_HEIGHT / 2 };
}

/**
 * Computes the point where a ray from this node's own center toward `towardPoint` crosses this
 * node's real rendered shape boundary.
 *
 * Steps:
 * 1. Degenerate case (towardPoint coincides with this node's own center, e.g. a true self-loop):
 *    return the center itself - the caller (EdgeLine) already special-cases self-loops separately
 *    and never uses this value for them.
 * 2. Circle: the boundary is exactly `center + r * unitDirection` - r is NODE_HEIGHT/2 - 2, the
 *    literal radius NodeShape.tsx's own <circle> uses, so this is exact, not approximate.
 * 3. Diamond (a square rotated 45°): the closed-form boundary along direction (dx,dy) from center
 *    is `center + t*(dx,dy)` where `t = 1 / (|dx|/halfWidth + |dy|/halfHeight)` - the standard
 *    L1-ellipse ("diamond") boundary formula, exact for the diamond NodeShape.tsx draws.
 * 4. Rect: standard axis-aligned-box ray intersection from the center - the smaller of the two
 *    parametric distances to the box's vertical vs horizontal edges.
 */
export function computeBoundaryPoint(position: NodePosition, shapeKind: NodeShapeKind, towardPoint: Point): Point {
  const center = nodeCenter(position);
  const dx = towardPoint.x - center.x;
  const dy = towardPoint.y - center.y;

  if (dx === 0 && dy === 0) {
    return center;
  }

  if (shapeKind === 'circle') {
    const r = NODE_HEIGHT / 2 - 2; // must match NodeShape.tsx's own circle radius exactly
    const dist = Math.hypot(dx, dy);
    return { x: center.x + (dx / dist) * r, y: center.y + (dy / dist) * r };
  }

  const halfWidth = NODE_WIDTH / 2;
  const halfHeight = NODE_HEIGHT / 2;

  if (shapeKind === 'diamond') {
    const t = 1 / (Math.abs(dx) / halfWidth + Math.abs(dy) / halfHeight);
    return { x: center.x + dx * t, y: center.y + dy * t };
  }

  // rect
  const tx = dx !== 0 ? halfWidth / Math.abs(dx) : Number.POSITIVE_INFINITY;
  const ty = dy !== 0 ? halfHeight / Math.abs(dy) : Number.POSITIVE_INFINITY;
  const t = Math.min(tx, ty);
  return { x: center.x + dx * t, y: center.y + dy * t };
}

/** Radius of the terminal node's circle - must match NodeShape.tsx's own <circle> (and computeBoundaryPoint above). */
const CIRCLE_RADIUS = NODE_HEIGHT / 2 - 2;

/**
 * Where a node's drag-to-connect port sits, in the node's own LOCAL coordinates (add the node's
 * position for canvas space): on the side the flow runs out of - the right edge in "horizontal"
 * direction, the bottom edge in "vertical" - and ON the node's real shape boundary rather than its
 * bounding box (a circle's right edge is inset from the box; a floating port would look detached).
 * Used by NodeShape to draw the port and by GraphCanvas to start the rubber-band line from it.
 */
export function computeOutPortOffset(shapeKind: NodeShapeKind, direction: LayoutDirection): Point {
  if (direction === 'horizontal') {
    return { x: shapeKind === 'circle' ? NODE_WIDTH / 2 + CIRCLE_RADIUS : NODE_WIDTH, y: NODE_HEIGHT / 2 };
  }
  return { x: NODE_WIDTH / 2, y: shapeKind === 'circle' ? NODE_HEIGHT / 2 + CIRCLE_RADIUS : NODE_HEIGHT };
}
