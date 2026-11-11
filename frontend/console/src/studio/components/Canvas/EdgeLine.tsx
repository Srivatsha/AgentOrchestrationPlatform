// File: EdgeLine.tsx
// Renders one graph edge - the other half of this chunk's own AX requirement: "the loop-back edge
// ... must be visually distinct, matching atlas §02's existing visual language." Atlas §02 draws
// both cycle-internal edges (the "no" branch into Fix/Transform AND the Fix->Validate loop-back
// polyline itself) in the accent color, with the closing edge specifically labeled "retry loop" -
// reproduced here as: any edge whose both endpoints belong to the same detected cycle renders in
// accent; the one edge among those that closes the loop (points to a node at an equal-or-shallower
// canvas column than its own source - see layout.ts) additionally renders as a curved path and
// carries the literal "retry loop" suffix on its label, exactly matching atlas §02's own text.
//
// Ordinary (non-loop-close) edges (added 2026-11-01, "enterprise grade" polish pass): previously a
// raw straight `L` line between the two nodes' real shape boundaries. Now a smooth cubic Bezier -
// see computeEdgeCurve below - the same "curved flowchart connector" technique real diagramming
// tools (Lucidchart, draw.io) use: each control point reaches out from its OWN endpoint along the
// main flow axis (x in "horizontal" direction, y in "vertical"), by a distance scaled to the
// edge's own length. Two nodes directly in line along the cross axis (e.g. a straight run of
// Start->Validate->Decision) have both control points sitting exactly on the same line as the two
// endpoints, so the curve still renders perfectly straight - only a branch that actually changes
// row/column (e.g. a decision's OnFailure branch into a different row) bows into a visible S-curve.
//
// Run overlay (build-run-visualizer, 2026-11-11): the optional `runState` prop marks an edge the run travelled
// ('taken': solid, thick, accent, accent arrowhead) or did not ('untaken': thin, dashed, muted), so the path a run
// took reads without colour (thickness and dash carry it too). Studio passes neither prop and is unchanged.
//
// Reconnect handles (added 2026-11-01): a SELECTED edge shows a draggable handle on each end; the
// author drags one onto a different node to re-attach that end. This file only reports the press
// (onReconnectStart) - GraphCanvas owns the rubber-band line, drop detection, and the single
// undoable REMOVE_EDGE + ADD_EDGE batch.

import type { EdgeConditionType } from '../../domain/types';
import type { LayoutDirection, NodePosition } from './layout';
import { computeBoundaryPoint, nodeCenter, type NodeShapeKind, type Point } from './nodeBoundary';

/** How much of an edge's own total length each control point reaches out along the main flow
 * axis - tuned so a long edge curves generously without its two control points ever crossing past
 * the other endpoint (which would read as an odd loop rather than a gentle bow). */
const CURVE_OFFSET_RATIO = 0.35;
/** A visible curve even between two very close nodes, so short edges don't look like plain lines. */
const CURVE_OFFSET_MIN = 24;
/** Caps how far a very long edge's control points reach, so an extreme edge never bows wildly off
 * to the side of the canvas. */
const CURVE_OFFSET_MAX = 140;

/** The two control points of an ordinary edge's cubic Bezier, plus the curve's own true midpoint
 * (used for label placement) - exported as a pure function of just the two boundary points and the
 * flow direction, so this file's own curve math is unit-testable without rendering any SVG/DOM. */
export interface EdgeCurve {
  readonly control1: Point;
  readonly control2: Point;
  readonly midpoint: Point;
}

/**
 * Computes an ordinary edge's smooth cubic-Bezier control points and midpoint - see this file's
 * own header for the technique and why it collapses to a straight line for two nodes directly in
 * line along the flow axis.
 *
 * Steps:
 * 1. Scale the curve's "reach" (how far each control point sits from its own endpoint) to the
 *    edge's own total length, clamped to [CURVE_OFFSET_MIN, CURVE_OFFSET_MAX].
 * 2. Apply that reach along the MAIN FLOW AXIS only (x for "horizontal", y for "vertical"), in
 *    whichever direction actually points from `from` toward `to` along that axis - so each control
 *    point always extends TOWARD the other endpoint, never backward past its own.
 * 3. The resulting cubic Bezier's true midpoint (the standard B(0.5) = 1/8 * (P0 + 3P1 + 3P2 + P3)
 *    formula) is returned alongside the control points, for the caller's label placement. For
 *    THIS curve's own symmetric construction (control1 - from and to - control2 are the same
 *    vector along the main axis) that midpoint is always exactly the straight chord's midpoint -
 *    returning it via the real formula rather than re-deriving the straight average is still the
 *    right call: it stays correct automatically if this curve's own offset formula ever becomes
 *    asymmetric (e.g. a future tweak that reaches further from one endpoint than the other).
 */
export function computeEdgeCurve(from: Point, to: Point, direction: LayoutDirection): EdgeCurve {
  const edgeLength = Math.hypot(to.x - from.x, to.y - from.y);
  const offset = Math.min(CURVE_OFFSET_MAX, Math.max(CURVE_OFFSET_MIN, edgeLength * CURVE_OFFSET_RATIO));

  const mainAxisDelta = direction === 'horizontal' ? to.x - from.x : to.y - from.y;
  const mainAxisSign = mainAxisDelta < 0 ? -1 : 1;

  const control1: Point =
    direction === 'horizontal' ? { x: from.x + mainAxisSign * offset, y: from.y } : { x: from.x, y: from.y + mainAxisSign * offset };
  const control2: Point =
    direction === 'horizontal' ? { x: to.x - mainAxisSign * offset, y: to.y } : { x: to.x, y: to.y - mainAxisSign * offset };

  const midpoint: Point = {
    x: 0.125 * (from.x + 3 * control1.x + 3 * control2.x + to.x),
    y: 0.125 * (from.y + 3 * control1.y + 3 * control2.y + to.y),
  };

  return { control1, control2, midpoint };
}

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
  /** Present => a selected edge shows end handles; called when the author presses one. */
  readonly onReconnectStart?: (edgeId: string, end: 'from' | 'to', e: React.PointerEvent<SVGGElement>) => void;
  /** True while one of this edge's ends is being dragged: the edge fades so the rubber band reads as its replacement. */
  readonly isBeingReconnected?: boolean;
  /** Run visualizer only: whether the watched run travelled this edge. Absent in Studio's editing canvas. */
  readonly runState?: 'taken' | 'untaken';
}

/**
 * Renders one edge as an SVG path with an arrowhead and an optional condition label.
 *
 * Steps:
 * 1. A normal edge renders as a smooth cubic Bezier between the two nodes' real shape boundaries
 *    (computeEdgeCurve, this file's own header); a loop-closing edge instead gets an offset
 *    quadratic Bezier control point above/beside the two nodes, so it reads visually as a real
 *    loop-back rather than overlapping other edges in a straight line.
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
  onReconnectStart,
  isBeingReconnected = false,
  runState,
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

  const colorClass = runState === 'taken' ? 'stroke-accent' : runState === 'untaken' ? 'stroke-ink-muted' : isCycleMember ? 'stroke-accent' : isSelected ? 'stroke-accent' : 'stroke-ink-soft';
  const labelColorClass = runState === 'untaken' ? 'fill-ink-muted' : isCycleMember || runState === 'taken' ? 'fill-accent' : 'fill-ink-soft';
  const strokeWidth = runState === 'taken' ? 3 : runState === 'untaken' ? 1.25 : isSelected ? 3 : 1.5;

  // The loop-closing curve bows OUT of the way of the main flow axis: upward (off Y) when the flow
  // itself reads left-to-right, leftward (off X) when it reads top-to-bottom - either way, off to
  // the side the main flow does NOT travel along, so it never overlaps the straight edges.
  const controlPoint = isLoopClose
    ? direction === 'horizontal'
      ? { x: (fromX + toX) / 2, y: Math.min(fromY, toY) - 60 }
      : { x: Math.min(fromX, toX) - 60, y: (fromY + toY) / 2 }
    : null;

  // An ordinary edge gets a smooth cubic Bezier (computeEdgeCurve, this file's own header) instead
  // of a raw straight line - only computed when it's actually used (not a loop-close), since the
  // loop-close quadratic curve above is unrelated, special-cased flowchart geometry.
  const bezier = controlPoint ? null : computeEdgeCurve({ x: fromX, y: fromY }, { x: toX, y: toY }, direction);

  const path = controlPoint
    ? `M ${fromX} ${fromY} Q ${controlPoint.x} ${controlPoint.y}, ${toX} ${toY}`
    : `M ${fromX} ${fromY} C ${bezier!.control1.x} ${bezier!.control1.y}, ${bezier!.control2.x} ${bezier!.control2.y}, ${toX} ${toY}`;

  // A loop-closing edge always gets the literal "retry loop" annotation, even when its own
  // condition is "Always" (the real atlas §02 shape: FixTransform -Always-> Validate IS the
  // loop-back edge) - every other "Always" edge stays unlabeled, matching atlas §02's own
  // convention that only a conditional (or loop-forming) edge carries a text label at all.
  const labelText = isLoopClose ? `${conditionType} (retry loop)` : conditionType === 'Always' ? null : conditionType;
  const labelX = controlPoint ? controlPoint.x : bezier!.midpoint.x;
  const labelY = controlPoint ? controlPoint.y + 4 : bezier!.midpoint.y - 6;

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
      data-run-edge={runState}
      className={`studio-edge-enter cursor-pointer focus:outline-none ${isBeingReconnected ? 'opacity-30' : ''}`}
    >
      <path
        d={path}
        fill="none"
        className={colorClass}
        strokeWidth={strokeWidth}
        strokeDasharray={runState === 'untaken' ? '5 4' : undefined}
        markerEnd={runState === 'taken' ? 'url(#studio-arrowhead-accent)' : 'url(#studio-arrowhead)'}
      />
      {labelText && (
        <text x={labelX} y={labelY} textAnchor="middle" className={`${labelColorClass} text-xs font-sans`}>
          {labelText}
        </text>
      )}
      {isSelected && onReconnectStart &&
        (['from', 'to'] as const).map((end) => {
          const point = end === 'from' ? fromPoint : toPoint;
          return (
            <g
              key={end}
              aria-hidden="true"
              data-testid={`edge-handle-${end}-${edgeId}`}
              transform={`translate(${point.x}, ${point.y})`}
              className="cursor-grab"
              onPointerDown={(e) => {
                if (e.pointerType === 'mouse' && e.button !== 0) return;
                e.stopPropagation();
                e.preventDefault();
                onReconnectStart(edgeId, end, e);
              }}
              onClick={(e) => e.stopPropagation()}
            >
              <title>{end === 'from' ? 'Drag to change the source node' : 'Drag to change the target node'}</title>
              <circle r={10} fill="transparent" />
              <circle r={5} className="fill-accent stroke-surface" strokeWidth={1.5} />
            </g>
          );
        })}
    </g>
  );
}
