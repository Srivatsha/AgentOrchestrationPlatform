// File: EdgeLine.tsx
// Renders one graph edge - the other half of this chunk's own AX requirement: "the loop-back edge
// ... must be visually distinct, matching atlas §02's existing visual language." Atlas §02 draws
// both cycle-internal edges (the "no" branch into Fix/Transform AND the Fix->Validate loop-back
// polyline itself) in the accent color, with the closing edge specifically labeled "retry loop" -
// reproduced here as: any edge whose both endpoints belong to the same detected cycle renders in
// accent; the one edge among those that closes the loop (points to a node at an equal-or-shallower
// canvas column than its own source - see layout.ts) additionally renders as a curved path and
// carries the literal "retry loop" suffix on its label, exactly matching atlas §02's own text.

import type { EdgeConditionType } from '../../domain/types';
import type { LayoutDirection, NodePosition } from './layout';
import { computeBoundaryPoint, nodeCenter, type NodeShapeKind } from './nodeBoundary';

/** Props for one rendered edge. */
export interface EdgeLineProps {
  readonly edgeId: string;
  readonly conditionType: EdgeConditionType;
  readonly fromPosition: NodePosition;
  readonly toPosition: NodePosition;
  /** The source/target node's own rendered shape - added 2026-11-01 so this edge can connect to
   * each node's REAL boundary (circle/diamond/rect) instead of a generic bounding-box corner. See
   * nodeBoundary.ts's own header for the bug this fixes. */
  readonly fromShapeKind: NodeShapeKind;
  readonly toShapeKind: NodeShapeKind;
  readonly isCycleMember: boolean;
  readonly isLoopClose: boolean;
  /** The canvas's current flow direction - added 2026-11-01 for vertical-flow support, so a
   * loop-closing edge curves OUT of the way of the main flow regardless of which axis that is:
   * upward (off the Y axis) in "horizontal" flow, leftward (off the X axis) in "vertical" flow. */
  readonly direction: LayoutDirection;
  readonly isSelected: boolean;
  readonly onSelect: (edgeId: string) => void;
}

/**
 * Renders one edge as an SVG path with an arrowhead and an optional condition label.
 *
 * Steps:
 * 1. Compute the straight-line midpoints between the two nodes' right/left edges for a normal
 *    edge, or an offset curved path (via a quadratic Bezier control point above the two nodes) for
 *    a loop-closing edge, so it reads visually as a real loop-back rather than overlapping other
 *    edges in a straight line.
 * 2. Color the path accent if it is a member of a detected cycle (per this file's own header);
 *    plain ink otherwise.
 * 3. Label the edge with its condition type, UNLESS the condition is "Always" AND it is not the
 *    loop-closing edge (atlas §02's own convention: an ordinary unconditional edge carries no
 *    label; only OnSuccess/OnFailure do). The loop-closing edge is always labeled, even when its
 *    own condition is "Always" - the real atlas §02 shape has FixTransform -Always-> Validate AS
 *    the loop-back edge, and it still carries atlas §02's own literal "retry loop" caption text.
 */
export function EdgeLine({
  edgeId,
  conditionType,
  fromPosition,
  toPosition,
  fromShapeKind,
  toShapeKind,
  isCycleMember,
  isLoopClose,
  direction,
  isSelected,
  onSelect,
}: EdgeLineProps) {
  // Each endpoint's true connection point is where a line toward the OTHER node's center crosses
  // THIS node's own real shape boundary - see nodeBoundary.ts's own header for why this replaced a
  // generic bounding-box corner (a visible floating-arrow gap on every circular node).
  const fromCenter = nodeCenter(fromPosition);
  const toCenter = nodeCenter(toPosition);
  const fromPoint = computeBoundaryPoint(fromPosition, fromShapeKind, toCenter);
  const toPoint = computeBoundaryPoint(toPosition, toShapeKind, fromCenter);
  const fromX = fromPoint.x;
  const fromY = fromPoint.y;
  const toX = toPoint.x;
  const toY = toPoint.y;

  const colorClass = isCycleMember ? 'stroke-accent' : isSelected ? 'stroke-accent' : 'stroke-ink-soft';
  const labelColorClass = isCycleMember ? 'fill-accent' : 'fill-ink-soft';

  // The loop-closing curve bows OUT of the way of the main flow axis: upward (off Y) when the flow
  // itself reads left-to-right, leftward (off X) when it reads top-to-bottom - either way, off to
  // the side the main flow does NOT travel along, so it never overlaps the straight edges.
  const controlPoint = isLoopClose
    ? direction === 'horizontal'
      ? { x: (fromX + toX) / 2, y: Math.min(fromY, toY) - 60 }
      : { x: Math.min(fromX, toX) - 60, y: (fromY + toY) / 2 }
    : null;

  const path = controlPoint
    ? `M ${fromX} ${fromY} Q ${controlPoint.x} ${controlPoint.y}, ${toX} ${toY}`
    : `M ${fromX} ${fromY} L ${toX} ${toY}`;

  // A loop-closing edge always gets the literal "retry loop" annotation, even when its own
  // condition is "Always" (the real atlas §02 shape: FixTransform -Always-> Validate IS the
  // loop-back edge) - every other "Always" edge stays unlabeled, matching atlas §02's own
  // convention that only a conditional (or loop-forming) edge carries a text label at all.
  const labelText = isLoopClose ? `${conditionType} (retry loop)` : conditionType === 'Always' ? null : conditionType;
  const labelX = controlPoint ? controlPoint.x : (fromX + toX) / 2;
  const labelY = controlPoint ? controlPoint.y + 4 : (fromY + toY) / 2 - 6;

  return (
    <g
      role="button"
      tabIndex={0}
      aria-label={`Edge ${edgeId}, condition ${conditionType}${isLoopClose ? ', loop-back retry edge' : ''}`}
      data-testid={`edge-${edgeId}`}
      onClick={() => onSelect(edgeId)}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          onSelect(edgeId);
        }
      }}
      className="studio-edge-enter cursor-pointer focus:outline-none"
    >
      <path d={path} fill="none" className={colorClass} strokeWidth={isSelected ? 3 : 1.5} markerEnd="url(#studio-arrowhead)" />
      {labelText && (
        <text x={labelX} y={labelY} textAnchor="middle" className={`${labelColorClass} text-xs font-sans`}>
          {labelText}
        </text>
      )}
    </g>
  );
}
