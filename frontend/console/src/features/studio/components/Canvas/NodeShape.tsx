// File: NodeShape.tsx
// Renders one graph node on the canvas, shaped and colored by its INodeTypeDefinition category -
// this is where this chunk's own AX requirement actually lands: the Human Approval node gets an
// accent-tint fill / accent stroke and the literal sublabel "HITL wait — pauses the run"
// (atlas §02's own visual language, reused verbatim rather than invented), a decision node is
// drawn as a diamond (matching atlas §02's polygon, and BPMN's own gateway convention), and a
// terminal node is drawn as a circle (BPMN's own start/end event convention - control-category
// nodes are the graph's only start/end points) rather than the heavier-stroke rectangle this
// shape used before the BPMN/Flowable-style visual pass (2026-10-30, merging Agent Studio into
// Console per the user's own "Flowable BPMN/cards standard" request). Action/human "task card"
// rectangles get a soft drop shadow (GraphCanvas.tsx's shared #studio-node-shadow filter) and a
// small category-icon badge in the top-left corner, the same elevated-card language Flowable's
// own node palette uses. Every color/spacing value here comes from a Tailwind utility backed by
// frontend/design-tokens/tokens.css - never a literal hex/px value.
//
// Run overlay (build-run-visualizer, 2026-11-11): the run badge removed in build-studio-run-polish is back, as
// the optional `runOverlay` prop, used only by the run detail page's read-only canvas. It draws a status ring
// and corner badge for the eight overlay states of runOverlay.ts. No state relies on colour alone: each has
// its own glyph and its own ring pattern (solid, dashed, dotted), and "not reached" is also faded. The optional
// `readOnly` prop removes every editing affordance (drag, connection port, "+") and keeps click/Enter selection,
// so Studio's editing behaviour is unchanged when neither prop is passed.
//
// Color-per-category (added 2026-11-01, "enterprise grade" polish pass): every category now gets
// its own subtle, tasteful tint instead of only "human" having one - see pickNodeColors below for
// the exact mapping and why each category got the token it did. A real validation error
// (hasBlockingIssue) still always wins the STROKE regardless of category - including for "human",
// which previously kept its accent-colored stroke even with a blocking issue, silently hiding the
// one thing a node's border color exists to warn about.
//
// Drag-to-reposition (added 2026-11-01, per the user's own explicit request - this REVERSES
// GraphCanvas.tsx's own prior "click-based, not drag" decision, see that file's header): a
// pointer-only affordance layered on top of the untouched click/keyboard selection flow below.
// Pointer-down starts tracking; pointer-move live-updates the node's position (converting the
// pointer's CLIENT coordinates into this node's own SVG user-space coordinates via the owning
// <svg>'s screen CTM, so it stays correct at any zoom level) by calling onPositionChange on every
// frame; pointer-up commits the final position (it was already "committed" the whole time, from
// the caller's point of view - GraphCanvas.tsx's override map IS the live position, there is no
// separate preview state). A genuine click is told apart from a drag purely by distance moved
// between pointer-down and pointer-up (DRAG_THRESHOLD_PX) - below it, the pointer-up's trailing
// click event still selects the node exactly as before; at or above it, that one click is swallowed
// (suppressNextClickRef) so a drag never ALSO re-selects/toggles whatever was under the cursor when
// it was released. Keyboard interaction (Enter/Space via onKeyDown) never touches this machinery at
// all, so a keyboard-only user's path is completely unchanged.
//
// Multi-select, group drag and drag-to-connect (added 2026-11-01): a modified click (Shift/Ctrl/Cmd)
// reports `additive` so the canvas toggles the node in the selection instead of replacing it; a drag
// reports onDragStart / onPositionChange / onDragEnd and GraphCanvas applies the same delta to the
// whole selection (this node only reports ITS OWN new position). On hover a small connection port
// appears on the side the flow runs out of; pressing it hands the gesture to GraphCanvas via
// onConnectStart, which owns the rubber-band line and drop detection. The inline "+" add-next
// affordance stays, moved one step further out along the flow so the two never overlap.

import { useRef } from 'react';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { GraphNode } from '../../domain/types';
import { RUN_OVERLAY_LABEL, type RunNodeOverlay } from '../../domain/runs/runOverlay';
import { RUN_BADGE } from './runBadgeStyle';
import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition } from './layout';
import { isTerminalDefinition } from '../../domain/nodeTypes/terminalNodeType';
import { shapeKindOf, computeOutPortOffset } from './nodeBoundary';
import { clientToSvgPoint } from './svgCoordinates';

/** How far beyond the connection port the "+" add-next affordance sits, in SVG units (horizontal flow). */
const ADD_NEXT_GAP = 24;

/** How far the pointer must move (in CSS pixels, not SVG user units - zoom-independent, matching
 * what a real finger/mouse actually travels on screen) between pointer-down and pointer-up before
 * a gesture counts as a drag instead of a click. Small enough that an intentional drag still
 * starts immediately; large enough that an ordinary click's inevitable sub-pixel mouse jitter never
 * accidentally swallows the click it was supposed to be. */
const DRAG_THRESHOLD_PX = 4;

/** Everything handlePointerMove/Up need to remember about an in-progress drag, captured once at
 * pointer-down. `moved` flips true the first time the pointer crosses DRAG_THRESHOLD_PX - before
 * that, this is indistinguishable from the start of an ordinary click. */
interface DragState {
  readonly svg: SVGSVGElement;
  readonly startClientX: number;
  readonly startClientY: number;
  readonly startSvgX: number;
  readonly startSvgY: number;
  readonly startPosition: NodePosition;
  moved: boolean;
}

/** Props for one rendered node. */
export interface NodeShapeProps {
  readonly node: GraphNode;
  readonly definition: INodeTypeDefinition | undefined;
  readonly position: NodePosition;
  readonly isStart: boolean;
  readonly isSelected: boolean;
  readonly hasBlockingIssue: boolean;
  /** `additive` is true for a Shift/Ctrl/Cmd click or key press: toggle in the selection instead of replacing it. */
  readonly onSelect: (nodeId: string, additive: boolean) => void;
  /** The canvas's flow direction - decides which side the connection port and "+" sit on. */
  readonly direction: LayoutDirection;
  /** True while this node is the highlighted valid drop target of a drag-to-connect / edge-reconnect gesture. */
  readonly isConnectTarget: boolean;
  /** Fired once when a pointer gesture on this node first crosses the drag threshold (before the first onPositionChange). */
  readonly onDragStart: (nodeId: string) => void;
  /** Fired when a gesture that became a drag ends. */
  readonly onDragEnd: () => void;
  /** Fired when the author presses this node's connection port - GraphCanvas takes over the gesture. */
  readonly onConnectStart: (nodeId: string, e: React.PointerEvent<SVGGElement>) => void;
  /** Added 2026-10-30 (Workflow Studio UX pass): opens the inline "add next step" popover
   * anchored to this node - see AddNextNodeMenu.tsx's own header for why this replaces the old
   * modal-palette + separate connect-mode flow. */
  readonly onRequestAddNext: (nodeId: string) => void;
  /** Added 2026-11-01 (drag-to-reposition): called live, on every pointer-move while this node is
   * being dragged, with its new SVG-user-space position - see this file's own header for the
   * click-vs-drag disambiguation and why there is no separate "commit" callback (the caller's own
   * override map already treats whatever this reports as the node's live position). */
  readonly onPositionChange: (nodeId: string, position: NodePosition) => void;
  /** Read-only mode (run visualizer): no drag, no connection port, no "+" - selection by click or Enter still works. */
  readonly readOnly?: boolean;
  /** How this node is drawn for a run being watched; absent in Studio's editing canvas. */
  readonly runOverlay?: RunNodeOverlay;
}

/**
 * Picks this node's fill/stroke Tailwind classes from its category (and, for a terminal node, its
 * own Outcome property) - every value is one of this codebase's existing design-token colors
 * (tokens.css via tailwind.config.js), never a literal hex, per this file's own header.
 *
 * Steps:
 * 1. "human" uses the gold human-tint/human tokens (owner decision 2026-11-11: with the red Swyft accent, the
 *    approval step was too close to the brand red and to danger).
 * 2. "decision" gets the warning tint - a gateway is a caution/branch point, the same role amber
 *    plays in every other diagramming tool's own gateway convention.
 * 3. The terminal type (by type id; the 'control' category is wider) reads its own Outcome config property: 'Failed' -> danger, anything else
 *    (the 'Succeeded' default, or no Outcome set at all) -> success - this is the EXACT mapping
 *    tokens.css's own header already documents ("Failed/Rejected -> danger ... Completed/Approved
 *    -> success"), so a Rejected terminal reads as a failure at a glance, not as a generic node.
 * 4. "action" (the default/most common category) gets a subtle neutral slate tint (surface-2) with
 *    its existing dark-ink stroke unchanged - deliberately the LEAST visually loud of the four, so
 *    the categories that actually carry status meaning (decision/control/human) are what draws the
 *    eye, not the plain task cards that make up the bulk of any real graph.
 * 5. hasBlockingIssue always wins the STROKE, overriding whatever the category above picked -
 *    including for "human", which previously kept its accent stroke even with a real validation
 *    error and so never visibly showed one.
 */
function pickNodeColors(category: string, isTerminal: boolean, properties: Readonly<Record<string, string>>, hasBlockingIssue: boolean): { fillClass: string; strokeClass: string } {
  let fillClass: string;
  let baseStrokeClass: string;

  if (category === 'human') {
    fillClass = 'fill-human-tint';
    baseStrokeClass = 'stroke-human';
  } else if (category === 'decision') {
    fillClass = 'fill-warning-tint';
    baseStrokeClass = 'stroke-warning';
  } else if (isTerminal) {
    const isFailedOutcome = properties.Outcome === 'Failed';
    fillClass = isFailedOutcome ? 'fill-danger-tint' : 'fill-success-tint';
    baseStrokeClass = isFailedOutcome ? 'stroke-danger' : 'stroke-success';
  } else {
    fillClass = 'fill-surface-2';
    baseStrokeClass = 'stroke-ink';
  }

  return { fillClass, strokeClass: hasBlockingIssue ? 'stroke-danger' : baseStrokeClass };
}

/**
 * Renders one node as an SVG group.
 *
 * Steps:
 * 1. Pick the shape per BPMN convention: a diamond "gateway" for "decision", a circle "event" for
 *    "control" (terminal/start-end), and an elevated rounded-rect "task card" (with a drop shadow
 *    and a category-icon badge) for everything else - color comes from pickNodeColors above.
 * 2. Render the node's display name, its type definition's own subLabel if any (e.g. the HITL
 *    sublabel), and a small "START" badge when this is the graph's designated start node.
 * 3. A selected node gets a visible accent focus ring (also reachable via keyboard - this SVG
 *    group is a real, labeled, tabbable button semantically, via role="button"/tabIndex/onKeyDown,
 *    not a mouse-only click target).
 * 4. Wire up pointer drag (see this file's own header) alongside the untouched click/keyboard
 *    selection path - handleActivate is shared by both onClick and onKeyDown exactly as before,
 *    now additionally gated by suppressNextClickRef so the one click trailing a real drag's
 *    pointer-up doesn't ALSO fire a selection.
 */
export function NodeShape({
  node,
  definition,
  position,
  isStart,
  isSelected,
  hasBlockingIssue,
  onSelect,
  direction,
  isConnectTarget,
  onDragStart,
  onDragEnd,
  onConnectStart,
  onRequestAddNext,
  onPositionChange,
  readOnly = false,
  runOverlay,
}: NodeShapeProps) {
  const category = definition?.category ?? 'action';
  const isDecision = category === 'decision';
  const isHuman = category === 'human';
  const isTerminal = isTerminalDefinition(definition);
  const isTaskCard = !isDecision && !isTerminal;

  const { fillClass, strokeClass } = pickNodeColors(category, isTerminal, node.properties, hasBlockingIssue);
  const strokeWidth = isTerminal ? 2 : 1;

  const label = node.displayName ?? node.nodeId;
  const subLabel = definition?.subLabel;

  const dragStateRef = useRef<DragState | null>(null);
  const suppressNextClickRef = useRef(false);

  const shapeKind = shapeKindOf(definition);
  const port = computeOutPortOffset(shapeKind, direction);
  // Horizontal: "+" continues past the port along the flow. Vertical: the port is on the bottom
  // edge, so "+" keeps its original right-edge spot (where AddNextNodeMenu's popover opens).
  const addNext = direction === 'horizontal' ? { x: port.x + ADD_NEXT_GAP, y: port.y } : { x: NODE_WIDTH, y: NODE_HEIGHT / 2 };

  /** Selects the node, adding to the selection when the modifier key is held. */
  const handleActivate = (additive: boolean) => {
    if (suppressNextClickRef.current) {
      // This click is the trailing click event from a drag gesture's pointer-up, not a real
      // click - swallow exactly this one, then go back to normal (the very next genuine click or
      // Enter/Space still selects as usual).
      suppressNextClickRef.current = false;
      return;
    }
    onSelect(node.nodeId, additive);
  };

  /** Starts a possible drag. It only becomes one past a small threshold, so a slightly shaky click still selects. */
  const handlePointerDown = (e: React.PointerEvent<SVGGElement>) => {
    // Ignore a non-primary mouse button (e.g. right-click for a context menu) - touch/pen report
    // button 0 too, so this never blocks them.
    if (e.pointerType === 'mouse' && e.button !== 0) {
      return;
    }
    const svg = e.currentTarget.ownerSVGElement;
    if (!svg) {
      return;
    }
    const startPoint = clientToSvgPoint(svg, e.clientX, e.clientY);
    if (!startPoint) {
      return;
    }
    dragStateRef.current = {
      svg,
      startClientX: e.clientX,
      startClientY: e.clientY,
      startSvgX: startPoint.x,
      startSvgY: startPoint.y,
      startPosition: position,
      moved: false,
    };
    e.currentTarget.setPointerCapture(e.pointerId);
  };

  /** Moves the node once the pointer has passed the drag threshold. */
  const handlePointerMove = (e: React.PointerEvent<SVGGElement>) => {
    const drag = dragStateRef.current;
    if (!drag) {
      return;
    }
    const movedClientPx = Math.hypot(e.clientX - drag.startClientX, e.clientY - drag.startClientY);
    if (!drag.moved && movedClientPx < DRAG_THRESHOLD_PX) {
      return;
    }
    if (!drag.moved) {
      drag.moved = true;
      onDragStart(node.nodeId);
    }
    const currentPoint = clientToSvgPoint(drag.svg, e.clientX, e.clientY);
    if (!currentPoint) {
      return;
    }
    onPositionChange(node.nodeId, {
      x: drag.startPosition.x + (currentPoint.x - drag.startSvgX),
      y: drag.startPosition.y + (currentPoint.y - drag.startSvgY),
    });
  };

  /** Ends the drag, or selects the node if the pointer never passed the threshold. */
  const handlePointerUp = (e: React.PointerEvent<SVGGElement>) => {
    const drag = dragStateRef.current;
    dragStateRef.current = null;
    if (drag?.moved) {
      suppressNextClickRef.current = true;
      onDragEnd();
    }
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
  };

  return (
    <g
      role="button"
      tabIndex={0}
      aria-label={`${label} node (${definition?.displayName ?? node.nodeType})${isStart ? ', start node' : ''}${runOverlay ? `, run status: ${RUN_OVERLAY_LABEL[runOverlay]}` : ''}`}
      aria-pressed={isSelected}
      data-node-id={node.nodeId}
      data-testid={`node-${node.nodeId}`}
      onClick={(e) => handleActivate(e.shiftKey || e.ctrlKey || e.metaKey)}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          handleActivate(e.shiftKey || e.ctrlKey || e.metaKey);
        }
      }}
      onPointerDown={readOnly ? undefined : handlePointerDown}
      onPointerMove={readOnly ? undefined : handlePointerMove}
      onPointerUp={readOnly ? undefined : handlePointerUp}
      onPointerCancel={readOnly ? undefined : handlePointerUp}
      className={`studio-node-enter group cursor-pointer focus:outline-none ${runOverlay === 'not-reached' ? 'opacity-60' : ''}`}
      data-run-overlay={runOverlay}
      transform={`translate(${position.x}, ${position.y})`}
    >
      {isDecision ? (
        <polygon
          points={`${NODE_WIDTH / 2},0 ${NODE_WIDTH},${NODE_HEIGHT / 2} ${NODE_WIDTH / 2},${NODE_HEIGHT} 0,${NODE_HEIGHT / 2}`}
          className={`${fillClass} ${strokeClass}`}
          strokeWidth={strokeWidth}
        />
      ) : isTerminal ? (
        <circle
          cx={NODE_WIDTH / 2}
          cy={NODE_HEIGHT / 2}
          r={NODE_HEIGHT / 2 - 2}
          className={`${fillClass} ${strokeClass}`}
          strokeWidth={strokeWidth}
        />
      ) : (
        <rect
          width={NODE_WIDTH}
          height={NODE_HEIGHT}
          rx={10}
          className={`${fillClass} ${strokeClass}`}
          strokeWidth={strokeWidth}
          filter="url(#studio-node-shadow)"
        />
      )}
      {isTaskCard && (
        <g transform="translate(10, 10)" aria-hidden="true">
          <circle r={7} className={isHuman ? 'fill-accent' : 'fill-ink-soft'} />
          {isHuman ? (
            <>
              <circle cy={-1.5} r={2} className="fill-surface" />
              <path d="M-3,4 a3,3 0 0 1 6,0 Z" className="fill-surface" />
            </>
          ) : (
            <path
              d="M-3.2,-3.2 L-1.5,-3.2 L-1,-4.4 L1,-4.4 L1.5,-3.2 L3.2,-3.2 L3.2,-1.5 L4.4,-1 L4.4,1 L3.2,1.5 L3.2,3.2 L1.5,3.2 L1,4.4 L-1,4.4 L-1.5,3.2 L-3.2,3.2 L-3.2,1.5 L-4.4,1 L-4.4,-1 L-3.2,-1.5 Z"
              className="fill-surface"
              transform="scale(0.72)"
            />
          )}
        </g>
      )}
      {isSelected && (
        <rect
          x={-4}
          y={-4}
          width={NODE_WIDTH + 8}
          height={NODE_HEIGHT + 8}
          rx={14}
          fill="none"
          className="stroke-accent"
          strokeWidth={2}
          strokeDasharray="4 2"
        />
      )}
      {isConnectTarget && (
        <rect x={-4} y={-4} width={NODE_WIDTH + 8} height={NODE_HEIGHT + 8} rx={14} fill="none" className="stroke-success" strokeWidth={2} pointerEvents="none" />
      )}
      {runOverlay && (
        <g data-testid={`node-run-${node.nodeId}`} data-run-visual={runOverlay} pointerEvents="none">
          <title>{RUN_OVERLAY_LABEL[runOverlay]}</title>
          {/* The ring follows the node's own shape (card, diamond or circle) so it never floats around empty space. */}
          {isDecision ? (
            <polygon
              points={`${NODE_WIDTH / 2},-5 ${NODE_WIDTH + 8},${NODE_HEIGHT / 2} ${NODE_WIDTH / 2},${NODE_HEIGHT + 5} -8,${NODE_HEIGHT / 2}`}
              fill="none"
              className={`${RUN_BADGE[runOverlay].ring} ${RUN_BADGE[runOverlay].pulse ? 'motion-safe:animate-pulse' : ''}`}
              strokeWidth={runOverlay === 'failed' ? 3 : 2}
              strokeDasharray={RUN_BADGE[runOverlay].dash}
              strokeLinejoin="round"
            />
          ) : isTerminal ? (
            <circle
              cx={NODE_WIDTH / 2}
              cy={NODE_HEIGHT / 2}
              r={NODE_HEIGHT / 2 + 3}
              fill="none"
              className={`${RUN_BADGE[runOverlay].ring} ${RUN_BADGE[runOverlay].pulse ? 'motion-safe:animate-pulse' : ''}`}
              strokeWidth={runOverlay === 'failed' ? 3 : 2}
              strokeDasharray={RUN_BADGE[runOverlay].dash}
            />
          ) : (
            <rect
              x={-3}
              y={-3}
              width={NODE_WIDTH + 6}
              height={NODE_HEIGHT + 6}
              rx={13}
              fill="none"
              className={`${RUN_BADGE[runOverlay].ring} ${RUN_BADGE[runOverlay].pulse ? 'motion-safe:animate-pulse' : ''}`}
              strokeWidth={runOverlay === 'failed' ? 3 : 2}
              strokeDasharray={RUN_BADGE[runOverlay].dash}
            />
          )}
          <g transform={`translate(${isDecision ? NODE_WIDTH * 0.75 + 2 : isTerminal ? NODE_WIDTH / 2 + 26 : NODE_WIDTH - 6}, ${isDecision ? NODE_HEIGHT * 0.25 - 4 : isTerminal ? NODE_HEIGHT / 2 - 26 : 6})`}>
            <circle r={9} className={`${RUN_BADGE[runOverlay].fill} ${RUN_BADGE[runOverlay].pulse ? 'motion-safe:animate-pulse' : ''}`} />
            <path
              d={RUN_BADGE[runOverlay].glyph}
              className={RUN_BADGE[runOverlay].filledGlyph ? 'fill-surface stroke-surface' : 'stroke-surface'}
              fill={RUN_BADGE[runOverlay].filledGlyph ? undefined : 'none'}
              strokeWidth={1.8}
              strokeLinecap="round"
              strokeLinejoin="round"
            />
          </g>
          {runOverlay === 'waiting-approval' && (
            <text x={NODE_WIDTH / 2} y={NODE_HEIGHT + 16} textAnchor="middle" className="fill-warning text-xs font-sans font-semibold">
              Waiting for approval
            </text>
          )}
        </g>
      )}
      <text x={NODE_WIDTH / 2} y={subLabel ? NODE_HEIGHT / 2 - 6 : NODE_HEIGHT / 2 + 4} textAnchor="middle" className="fill-ink text-sm font-sans">
        {label}
      </text>
      {subLabel && (
        <text x={NODE_WIDTH / 2} y={NODE_HEIGHT / 2 + 12} textAnchor="middle" className="fill-ink-soft text-xs font-sans">
          {subLabel}
        </text>
      )}
      {isStart && (
        <text x={NODE_WIDTH / 2} y={-8} textAnchor="middle" className="fill-accent text-xs font-sans font-semibold">
          START
        </text>
      )}

      {!readOnly && (
        <>
      {/* Transparent hover bridge: keeps the group "hovered" while the pointer travels from the
          node's edge out to the port / "+" (otherwise the gap between them is unpainted and the
          affordances would blink out mid-reach). Sits behind them. */}
      <rect
        x={direction === 'horizontal' ? port.x - 6 : NODE_WIDTH / 2 - 16}
        y={direction === 'horizontal' ? NODE_HEIGHT / 2 - 16 : port.y - 6}
        width={direction === 'horizontal' ? ADD_NEXT_GAP + 24 : 32}
        height={direction === 'horizontal' ? 32 : 30}
        fill="transparent"
        aria-hidden="true"
      />

      {/* Drag-to-connect port - on the side the flow runs out of, distinct from the "+" below
          (solid accent disc = add a NEW step; hollow ring = link to an EXISTING node). Pointer-only:
          the keyboard path for the same job is the toolbar's Connect mode. */}
      <g
        aria-hidden="true"
        data-testid={`node-port-${node.nodeId}`}
        className="cursor-crosshair opacity-0 transition-opacity duration-150 group-hover:opacity-100"
        transform={`translate(${port.x}, ${port.y})`}
        onPointerDown={(e) => {
          if (e.pointerType === 'mouse' && e.button !== 0) return;
          e.stopPropagation();
          e.preventDefault();
          onConnectStart(node.nodeId, e);
        }}
        onClick={(e) => e.stopPropagation()}
      >
        <title>Drag to another node to connect</title>
        <circle r={10} fill="transparent" />
        <circle r={5.5} className="fill-surface stroke-accent" strokeWidth={2} />
      </g>

      {/* The "add next step" affordance - invisible until the node is hovered/focused, per
          Flowable's own convention of only showing authoring chrome near the element the author is
          actually looking at, not cluttering every node on the canvas at once. */}
      <g
        role="button"
        tabIndex={0}
        aria-label={`Add a step after ${label}`}
        data-testid={`node-add-next-${node.nodeId}`}
        className="opacity-0 transition-opacity duration-150 group-hover:opacity-100 group-focus-within:opacity-100 focus:opacity-100"
        transform={`translate(${addNext.x}, ${addNext.y})`}
        onClick={(e) => {
          e.stopPropagation();
          onRequestAddNext(node.nodeId);
        }}
        onKeyDown={(e) => {
          if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            e.stopPropagation();
            onRequestAddNext(node.nodeId);
          }
        }}
        // Stops the parent group's own handlePointerDown from starting a drag when the author is
        // actually pressing this "+" affordance - without this, pressing it would both open the
        // popover (via onClick above) AND register as the start of a (zero-movement) drag gesture.
        onPointerDown={(e) => e.stopPropagation()}
      >
        <circle r={9} className="fill-accent" />
        <path d="M-4,0 L4,0 M0,-4 L0,4" className="stroke-surface" strokeWidth={1.75} strokeLinecap="round" />
      </g>
        </>
      )}
    </g>
  );
}
