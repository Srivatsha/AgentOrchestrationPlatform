// File: FlowEdge.tsx
// Draws one edge: the routed right-angle line, its arrowhead, an optional label, and (when selected)
// a draggable handle on each end for re-attaching it. The line geometry comes from `routeEdge`; what
// the line SAYS (label text, colour, dash, which side it leaves by) comes from the host's edge style
// function, so this file never knows what a condition or a node type means.
//
// Run view: `runState` marks an edge the run travelled ('taken': thick) or did not ('untaken': thin,
// dashed). Thickness and dash carry the meaning without colour; the host may add colour through its style.
//
// This file only reports presses (select, reconnect start); FlowCanvas owns the gesture and the host owns saving.

import type { PointerEvent as ReactPointerEvent } from 'react';
import { edgeLabelBox, routeEdge, type RouteEnd, type RouteOptions } from './routing';
import type { LayoutDirection, Point, PortSide, Rect } from './types';

/** What the canvas needs to know about an edge to draw it. */
export interface FlowEdgeData {
  readonly id: string;
  readonly from: string;
  readonly to: string;
  /** This edge closes a loop (points back against the flow); it is routed underneath the flow. */
  readonly loop?: boolean;
  /** Route this line around an area between its ends, along this lane (see `RouteOptions.bypass`); a For Each's exit line uses it to pass the frame. */
  readonly bypass?: { readonly lane: number };
  /** A loop-closing line's distance from the nodes (see `RouteOptions.loopClearance`). */
  readonly loopClearance?: number;
  /** Explicit route through corner points (see `RouteOptions.via`); a For Each's line into its body uses it to enter the frame below the header band. */
  readonly via?: RouteOptions['via'];
  /** Run view only: whether the watched run travelled this edge. Absent when no run is shown. */
  readonly runState?: 'taken' | 'untaken';
  /** Set by the canvas for an edge that joins a shared lane with others into the same target (see bundles.ts). */
  readonly bundle?: { readonly lane: number; readonly role: 'trunk' | 'stub' };
}

/** How the host wants one edge to look and read. Every field is optional; the defaults are neutral. */
export interface FlowEdgeStyle {
  /** Text drawn on the line. */
  readonly label?: string;
  /** Where the label sits: the middle of the line (default) or near the source. */
  readonly labelPosition?: 'middle' | 'source';
  /**
   * Which side of the line the label sits on. 'before' is above a horizontal run and to the left of a vertical one; 'after' is below and to the right.
   * Default: above a horizontal run, to the right of a vertical one. A host uses it to keep a label off a frame the line runs beside.
   */
  readonly labelSide?: 'before' | 'after';
  /**
   * Draw the label on a pill (a rounded box filled with the surface colour and outlined in the line's colour) instead of bare text.
   * The pill sits centred on its run, so the line never strikes through the text; with `labelSide` set it sits beside the run instead.
   */
  readonly labelPill?: boolean;
  /**
   * Let the canvas place the label (always on a pill): it picks a straight run and a spot that touches no node, caption or other label (labels.ts).
   * Without it the label sits where `labelPosition`, `labelSide` and `labelPill` say.
   */
  readonly labelAuto?: boolean;
  /** Lines with the same key and the same target share one lane and enter the target once (bundles.ts); absent means the line is never bundled. */
  readonly bundleKey?: string;
  /** Any CSS colour or `var(...)` for the line and arrowhead. */
  readonly color?: string;
  /** Colour of the label; defaults to the line colour. */
  readonly labelColor?: string;
  /** Draw the line dashed. */
  readonly dashed?: boolean;
  /** Stroke width; defaults by selection and run state. */
  readonly width?: number;
  /** Force the side the line leaves the source by (for example a decision's corner). */
  readonly sourcePort?: PortSide;
  /** Force the side the line enters the target by. */
  readonly targetPort?: PortSide;
  /** Fan-out ('out') or fan-in ('in'): turn on a trunk shared with the other lines of the same fan (see `RouteOptions.trunk`). */
  readonly trunk?: 'out' | 'in';
  /** Screen-reader name of the edge. */
  readonly ariaLabel?: string;
}

/** Props for one rendered edge. */
export interface FlowEdgeProps {
  readonly edge: FlowEdgeData;
  readonly from: RouteEnd;
  readonly to: RouteEnd;
  readonly direction: LayoutDirection;
  readonly style: FlowEdgeStyle;
  readonly isSelected: boolean;
  readonly onSelect: (edgeId: string) => void;
  /** Present: a selected edge shows end handles, and this is called when one is pressed. */
  readonly onReconnectStart?: (edgeId: string, end: 'from' | 'to', e: ReactPointerEvent<SVGGElement>) => void;
  /** True while one of this edge's ends is being dragged: the edge fades so the rubber band reads as its replacement. */
  readonly isBeingReconnected?: boolean;
  /** Extra class for the edge group (the host uses it for an entrance animation). */
  readonly className?: string;
  /** Where this line hops over crossing vertical lines (computed by the canvas from every route). */
  readonly hops?: readonly Point[];
  /** Boxes the line must route around (see `RouteOptions.obstacles`). */
  readonly obstacles?: readonly Rect[];
  /**
   * Where the canvas placed this edge's label pill (see labels.ts). A rectangle draws the label there; null draws no label (a duplicate on a
   * bundled lane); absent keeps the label's own placement.
   */
  readonly labelRect?: Rect | null;
}

/**
 * Renders one edge.
 *
 * Steps:
 * 1. Route the line between the two nodes' side ports (`routeEdge`), honouring the style's forced ports and the edge's loop flag.
 * 2. Pick colour, width and dash from the style, falling back to neutral defaults, then to the run state (taken thick, untaken thin and dashed) and selection.
 * 3. Draw the path, the arrowhead (a triangle aligned with the last segment, same colour) and the label if any.
 * 4. The group is a keyboard-focusable button: Enter or Space selects the edge.
 * 5. A selected edge with `onReconnectStart` shows a handle on each end.
 */
export function FlowEdge({ edge, from, to, direction, style, isSelected, onSelect, onReconnectStart, isBeingReconnected = false, className = '', hops, obstacles, labelRect }: FlowEdgeProps) {
  const route = routeEdge({ from, to, direction, loop: edge.loop, fromSide: style.sourcePort, toSide: style.targetPort, trunk: style.trunk, hops, bypass: edge.bypass, loopClearance: edge.loopClearance, via: edge.via, obstacles, bundle: edge.bundle });
  const legacyPill = style.label && style.labelPill && !(style.labelAuto && labelRect !== undefined) ? edgeLabelBox(route, style.label, { atSource: style.labelPosition === 'source', side: style.labelSide }) : undefined;
  const pill = style.label && style.labelAuto && labelRect !== undefined ? (labelRect ?? undefined) : legacyPill;
  const labelDropped = style.labelAuto && labelRect === null;
  const defaultColor = isSelected ? 'var(--flow-accent, #2563eb)' : 'var(--flow-edge-color, #64748b)';
  const color = style.color ?? (edge.runState === 'untaken' ? 'var(--flow-edge-muted, #94a3b8)' : defaultColor);
  const width = style.width ?? (edge.runState === 'taken' ? 3 : edge.runState === 'untaken' ? 1.25 : isSelected ? 3 : 1.5);
  const dash = edge.runState === 'untaken' ? '5 4' : style.dashed ? '6 4' : undefined;
  const labelColor = style.labelColor ?? color;
  const labelAtSource = style.labelPosition === 'source';
  const labelPoint = labelAtSource ? route.sourceLabelPoint : route.labelPoint;
  const labelHorizontal = labelAtSource ? route.sourceLabelHorizontal : route.labelHorizontal;
  // Label spot: above (horizontal run) or right (vertical run) by default; `labelSide` flips it to the other side of the line.
  const labelBelowOrLeft = style.labelSide === 'after' ? labelHorizontal : style.labelSide === 'before' ? !labelHorizontal : false;
  const labelX = labelHorizontal ? labelPoint.x : labelBelowOrLeft ? labelPoint.x - 8 : labelPoint.x + 8;
  const labelY = labelHorizontal ? (labelBelowOrLeft ? labelPoint.y + 16 : labelPoint.y - 6) : labelPoint.y + 4;
  const labelAnchor = labelHorizontal ? 'middle' : labelBelowOrLeft ? 'end' : 'start';

  return (
    <g
      role="button"
      tabIndex={0}
      aria-label={style.ariaLabel ?? `Edge ${edge.id}`}
      data-testid={`edge-${edge.id}`}
      data-run-edge={edge.runState}
      onClick={() => onSelect(edge.id)}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          onSelect(edge.id);
        }
      }}
      className={className || undefined}
      style={{ cursor: 'pointer', outline: 'none', opacity: isBeingReconnected ? 0.3 : undefined }}
    >
      {/* A wider invisible stroke so a thin line is easy to hit with the pointer. */}
      <path d={route.path} fill="none" stroke="transparent" strokeWidth={12} />
      <path d={route.path} fill="none" stroke={color} strokeWidth={width} strokeDasharray={dash} strokeLinejoin="round" data-testid={`edge-path-${edge.id}`} />
      {route.arrowVisible && <polygon points={route.arrow.points} fill={color} stroke={color} strokeWidth={1} strokeLinejoin="round" data-testid={`edge-arrow-${edge.id}`} />}
      {pill && (
        <rect x={pill.x} y={pill.y} width={pill.width} height={pill.height} rx={pill.height / 2} fill="var(--flow-label-bg, var(--color-surface, #ffffff))" stroke={color} strokeWidth={1} data-testid={`edge-label-pill-${edge.id}`} />
      )}
      {style.label && !labelDropped && (
        <text
          x={pill ? pill.x + pill.width / 2 : labelX}
          y={pill ? pill.y + pill.height / 2 : labelY}
          textAnchor={pill ? 'middle' : labelAnchor}
          dominantBaseline={pill ? 'central' : undefined}
          fill={labelColor}
          style={{ fontSize: 'var(--flow-label-size, 12px)', fontFamily: 'var(--flow-font, inherit)' }}
          data-testid={`edge-label-${edge.id}`}
        >
          {style.label}
        </text>
      )}
      {isSelected &&
        onReconnectStart &&
        (['from', 'to'] as const).map((end) => {
          const point = end === 'from' ? route.points[0] : route.points[route.points.length - 1];
          return (
            <g
              key={end}
              aria-hidden="true"
              data-testid={`edge-handle-${end}-${edge.id}`}
              transform={`translate(${point.x}, ${point.y})`}
              style={{ cursor: 'grab' }}
              onPointerDown={(e) => {
                if (e.pointerType === 'mouse' && e.button !== 0) return;
                e.stopPropagation();
                e.preventDefault();
                onReconnectStart(edge.id, end, e);
              }}
              onClick={(e) => e.stopPropagation()}
            >
              <title>{end === 'from' ? 'Drag to change the source node' : 'Drag to change the target node'}</title>
              <circle r={10} fill="transparent" />
              <circle r={5} fill="var(--flow-accent, #2563eb)" stroke="var(--flow-surface, #ffffff)" strokeWidth={1.5} />
            </g>
          );
        })}
    </g>
  );
}
