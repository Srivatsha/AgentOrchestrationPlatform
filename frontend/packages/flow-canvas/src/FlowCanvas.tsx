// File: FlowCanvas.tsx
// The reusable graph canvas: an SVG that draws nodes and routed right-angle edges and handles every
// generic gesture on them. It does not know what a node is. The host passes nodes (id, position,
// outline, label), edges (from, to, whether it closes a loop, the run state if a run is shown), a
// function that draws each node's body, a function that styles each edge (label, colour, dash, port),
// the zoom, and the selection. The canvas reports intent back: select, move, connect, reconnect. It
// never saves, fetches or decides what a connection means (the host's `canDrop` says what is legal).
//
// Gestures, all additional to the keyboard path a keyboard-only user has (focus, Enter or Space to
// select, and whatever shortcuts the host binds): click to select, Shift/Ctrl/Cmd click to add, drag
// a node (the whole selection moves together), drag empty canvas for a marquee, drag from a node's port
// to connect, drag the end handle of a selected edge to reconnect. Escape cancels a connect gesture.
//
// Frames (build-studio-loop-frame): the host may pass generic frames (frames.ts, FlowFrame.tsx): tinted areas drawn behind a set of
// nodes, with a header, a collapse toggle and an optional progress line. A collapsed frame hides its members and re-attaches crossing
// lines to its owner node. The canvas knows nothing about what a frame means; frame areas take no pointer events, so nodes, ports and
// lines inside one behave exactly as before. `moveWith` lets the host drag extra nodes with one, `onDragEnd` reports where a drag ended.
//
// Updated 2026-11-29 (run page loop frame fix): a frame is drawn in two passes, its tinted area under the lines and its header over
// them (below the nodes), so a line that crosses a header disappears behind the words; an edge may carry a `bypass` lane to run around an area.
//
// Zoom is owned by the host (it sizes the SVG here); wheel and pinch zoom live in `useWheelZoom`,
// attached to the host's scrolling viewport. Dots (`showDots`) are drawn in canvas units behind the
// content. Read-only mode (a run being watched) drops every editing gesture; selection still works.

import { useEffect, useMemo, useRef, useState, type PointerEvent as ReactPointerEvent, type ReactNode } from 'react';
import { DotGrid } from './dots';
import { FlowEdge, type FlowEdgeData, type FlowEdgeStyle } from './FlowEdge';
import { FlowFrame } from './FlowFrame';
import { collapseFrames, computeFrameBounds, type FlowFrameData } from './frames';
import { FlowNodeFrame, type FlowNodeRenderContext } from './FlowNodeFrame';
import { computeContentSize, nodesInRect, rectFromPoints, translatePositions } from './geometry';
import { ARROW_LENGTH, arrowheadFor, edgeLabelBox, findHops, routeEdge } from './routing';
import { computeBoundaryPoint, computeOutPortOffset } from './shapes';
import { clientToSvgPoint, nodeIdAtClientPoint } from './svgCoordinates';
import type { LayoutDirection, NodePosition, Point, Rect, ShapeKind } from './types';

/** CSS pixels a background press must travel before it counts as a marquee drag rather than a click on empty canvas. */
const MARQUEE_THRESHOLD_PX = 4;

/** What the canvas needs to know about a node. */
export interface FlowCanvasNode {
  readonly id: string;
  readonly position: NodePosition;
  readonly shape: ShapeKind;
  /** Screen-reader name of the node. */
  readonly ariaLabel: string;
  /** Extra class for the node group. */
  readonly className?: string;
  /** Extra `data-*` attributes for the node group. */
  readonly attributes?: Readonly<Record<string, string | undefined>>;
}

/** A connect or reconnect gesture in progress, as `canDrop` sees it. */
export type FlowGesture =
  | { readonly kind: 'connect'; readonly fromNodeId: string }
  | { readonly kind: 'reconnect'; readonly edgeId: string; readonly end: 'from' | 'to' };

/** Props for the canvas. */
export interface FlowCanvasProps {
  readonly nodes: readonly FlowCanvasNode[];
  readonly edges: readonly FlowEdgeData[];
  /** Frames drawn behind the nodes (see frames.ts). A collapsed frame hides its members and re-attaches the lines that cross its border to its owner node. */
  readonly frames?: readonly FlowFrameData[];
  /** A frame header was clicked: select the frame's owner node. */
  readonly onSelectFrameOwner?: (ownerNodeId: string, additive: boolean) => void;
  /** A frame's collapse toggle was used. Absent hides the toggle. */
  readonly onToggleFrame?: (frameId: string) => void;
  /** A drag of one or more nodes ended (they moved). Lets the host react to where they were released, for example into or out of a frame. */
  readonly onDragEnd?: (movedNodeIds: readonly string[]) => void;
  /** Extra nodes that must travel with a dragged node (a frame's members move with its owner). */
  readonly moveWith?: (nodeId: string) => readonly string[];
  readonly direction: LayoutDirection;
  /** The current zoom factor (1 = 100%). */
  readonly zoom: number;
  readonly selectedNodeIds: ReadonlySet<string>;
  readonly selectedEdgeId: string | null;
  /** Draws a node's body in node-local coordinates. */
  readonly renderNode: (context: FlowNodeRenderContext) => ReactNode;
  /** Says how an edge looks and reads (label, colour, dash, forced ports). */
  readonly edgeStyle: (edge: FlowEdgeData) => FlowEdgeStyle;
  /** Whether dropping the gesture on this node would make a legal connection; default: always legal. */
  readonly canDrop?: (gesture: FlowGesture, nodeId: string) => boolean;
  readonly onSelectNode: (nodeId: string, additive: boolean) => void;
  readonly onSelectEdge: (edgeId: string) => void;
  /** Sets the node selection directly (marquee result, or a drag starting on an unselected node). `additive` unions with the current selection. */
  readonly onSetNodeSelection: (nodeIds: readonly string[], additive: boolean) => void;
  /** Empty canvas was clicked: clear node and edge selection. */
  readonly onClearSelection: () => void;
  /** A drag-to-connect finished on a node. */
  readonly onConnect: (fromNodeId: string, toNodeId: string) => void;
  /** An edge end was dragged onto a node. */
  readonly onReconnect: (edgeId: string, end: 'from' | 'to', newNodeId: string) => void;
  /** Node positions changed by a drag (the dragged node, or the whole selection). */
  readonly onMoveNodes: (updates: ReadonlyMap<string, NodePosition>) => void;
  /** A connect or reconnect gesture began (the host can close its own popovers). */
  readonly onGestureStart?: () => void;
  /** Read-only (a run being watched): no drag, connect, reconnect or marquee; selection still works. */
  readonly readOnly?: boolean;
  /** Draw the dot grid behind the content. */
  readonly showDots?: boolean;
  /** Colour of the dots (any CSS colour or `var(...)`). */
  readonly dotColor?: string;
  /** SVG `<defs>` content for the host's node drawings (filters, gradients). */
  readonly defs?: ReactNode;
  /** Extra content drawn last, on top (the host's popovers). */
  readonly children?: ReactNode;
  readonly ariaLabel: string;
  /** `data-testid` of the SVG. */
  readonly testId?: string;
  /** Class for the SVG element. */
  readonly className?: string;
  /** Entrance-animation (or similar) classes for node groups and edge groups. */
  readonly nodeClassName?: string;
  readonly edgeClassName?: string;
}

/** A connect or reconnect gesture in progress, with the data the canvas keeps for it. */
type ActiveGesture =
  | { readonly kind: 'connect'; readonly fromNodeId: string; readonly pointer: Point }
  | { readonly kind: 'reconnect'; readonly edgeId: string; readonly end: 'from' | 'to'; readonly fixedNodeId: string; readonly pointer: Point };

/** A marquee box-select in progress (canvas-unit corners; client start kept to measure the click-vs-drag threshold in real pixels). */
interface MarqueeState {
  readonly start: Point;
  readonly current: Point;
  readonly startClientX: number;
  readonly startClientY: number;
  readonly additive: boolean;
  readonly moved: boolean;
}

/**
 * Renders the canvas.
 *
 * Steps:
 * 1. Index the nodes by id; edges whose ends are missing are skipped.
 * 2. Draw, back to front: the dot grid (if on), an empty-canvas hit target (a click clears the selection, a drag draws a marquee and selects every node it touches), the edges, the nodes, the rubber band and marquee, then the host's children.
 * 3. Dragging a node: if it is selected the whole selection moves by the same (clamped) delta; otherwise it becomes the sole selection and moves alone. Moves are reported as one map per pointer move.
 * 4. A connect or reconnect gesture tracks the pointer on `window` (the gesture leaves the SVG), draws a dashed rubber band, highlights a legal drop node, and reports the result on release. Escape cancels.
 * 5. Size the viewBox to the content times `zoom` (at least the visible area when dots are on); the host's scrolling wrapper scrolls natively.
 */
export function FlowCanvas({
  nodes: allNodes,
  edges: allEdges,
  frames: allFrames,
  onSelectFrameOwner,
  onToggleFrame,
  moveWith,
  onDragEnd,
  direction,
  zoom,
  selectedNodeIds,
  selectedEdgeId,
  renderNode,
  edgeStyle,
  canDrop,
  onSelectNode,
  onSelectEdge,
  onSetNodeSelection,
  onClearSelection,
  onConnect,
  onReconnect,
  onMoveNodes,
  onGestureStart,
  readOnly = false,
  showDots = false,
  dotColor,
  defs,
  children,
  ariaLabel,
  testId = 'flow-canvas',
  className,
  nodeClassName,
  edgeClassName,
}: FlowCanvasProps) {
  const svgRef = useRef<SVGSVGElement>(null);
  // Collapsed frames hide their members and re-attach crossing lines to the owner box (frames.ts).
  const view = useMemo(() => collapseFrames(allNodes, allEdges, allFrames ?? []), [allNodes, allEdges, allFrames]);
  const nodes = view.nodes;
  const edges = view.edges;
  const frameBounds = useMemo(() => computeFrameBounds(view.frames, new Map(allNodes.map((n) => [n.id, n.position])), direction), [view.frames, allNodes, direction]);
  const nodesById = useMemo(() => new Map(nodes.map((n) => [n.id, n])), [nodes]);
  // Line jumps: route every edge once, then give each horizontal segment a small hop where another line's vertical segment crosses it.
  const lineExtent = { width: 0, height: 0 };
  const hopsByEdge = (() => {
    const routes = new Map<string, readonly Point[]>();
    for (const edge of edges) {
      const from = nodesById.get(edge.from);
      const to = nodesById.get(edge.to);
      if (!from || !to) continue;
      const style = edgeStyle(edge);
      const route = routeEdge({ from: { position: from.position, shape: from.shape }, to: { position: to.position, shape: to.shape }, direction, loop: edge.loop, fromSide: style.sourcePort, toSide: style.targetPort, trunk: style.trunk, bypass: edge.bypass, loopClearance: edge.loopClearance, via: edge.via });
      routes.set(edge.id, route.points);
      // The canvas must be big enough to hold every line and label pill, so a lane or label past the last node is never cut off.
      for (const p of route.points) {
        lineExtent.width = Math.max(lineExtent.width, p.x + 24);
        lineExtent.height = Math.max(lineExtent.height, p.y + 24);
      }
      if (style.label && style.labelPill) {
        const box = edgeLabelBox(route, style.label, { atSource: style.labelPosition === 'source', side: style.labelSide });
        lineExtent.width = Math.max(lineExtent.width, box.x + box.width + 24);
        lineExtent.height = Math.max(lineExtent.height, box.y + box.height + 24);
      }
    }
    const result = new Map<string, Point[]>();
    for (const [id, points] of routes) {
      const others = [...routes].filter(([otherId]) => otherId !== id).map(([, p]) => p);
      const hops = findHops(points, others);
      if (hops.length > 0) result.set(id, hops);
    }
    return result;
  })();
  const positions = useMemo(() => new Map(nodes.map((n) => [n.id, n.position])), [nodes]);
  const [gesture, setGesture] = useState<ActiveGesture | null>(null);
  const [hoverTargetId, setHoverTargetId] = useState<string | null>(null);
  const [marquee, setMarquee] = useState<MarqueeState | null>(null);
  const dragStartsRef = useRef<ReadonlyMap<string, NodePosition> | null>(null);
  const [viewport, setViewport] = useState<{ width: number; height: number } | null>(null);

  // With dots on, the canvas grows to at least fill its scrolling parent, so the dots (and the empty-canvas
  // hit target) cover the whole visible area instead of stopping at the last node.
  useEffect(() => {
    const parent = svgRef.current?.parentElement;
    if (!showDots || !parent) {
      setViewport(null);
      return;
    }
    /**
     * Copies the parent's visible size into state.
     * Steps:
     * 1. Skip when the parent's outer box (offset size) is unchanged since the last measure. A scrollbar appearing or
     *    disappearing changes the client size but not the outer box; re-measuring then made the canvas shrink (bar
     *    gone), grow (bar back) and so on, which showed as flickering scrollbars.
     * 2. Otherwise store the client size.
     */
    let lastOuter = '';
    const measure = () => {
      const outer = `${parent.offsetWidth}x${parent.offsetHeight}`;
      if (outer === lastOuter) return;
      lastOuter = outer;
      setViewport({ width: parent.clientWidth, height: parent.clientHeight });
    };
    measure();
    const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(measure) : null;
    observer?.observe(parent);
    return () => observer?.disconnect();
  }, [showDots]);

  /** Remembers where a node drag began, so a multi-selection moves together. */
  const handleDragStart = (nodeId: string) => {
    const base = selectedNodeIds.has(nodeId) ? Array.from(selectedNodeIds) : [nodeId];
    const movingIds = Array.from(new Set(base.flatMap((id) => [id, ...(moveWith?.(id) ?? [])])));
    if (!selectedNodeIds.has(nodeId)) onSetNodeSelection([nodeId], false);
    const starts = new Map<string, NodePosition>();
    for (const id of movingIds) {
      const p = positions.get(id);
      if (p) starts.set(id, p);
    }
    dragStartsRef.current = starts;
  };

  /** Moves the dragged node (and its selection) live, reporting the new positions. */
  const handlePositionChange = (nodeId: string, position: NodePosition) => {
    const starts = dragStartsRef.current;
    const anchorStart = starts?.get(nodeId);
    if (!starts || !anchorStart) {
      onMoveNodes(new Map([[nodeId, position]]));
      return;
    }
    onMoveNodes(translatePositions(starts, starts.keys(), position.x - anchorStart.x, position.y - anchorStart.y));
  };

  /** Forgets the drag. */
  const handleDragEnd = () => {
    const moved = dragStartsRef.current ? Array.from(dragStartsRef.current.keys()) : [];
    dragStartsRef.current = null;
    if (moved.length > 0) onDragEnd?.(moved);
  };

  /** Whether dropping the active gesture on `nodeId` is legal (never a node the gesture started from). */
  const isValidDrop = (g: ActiveGesture, nodeId: string): boolean => {
    const plain: FlowGesture = g.kind === 'connect' ? { kind: 'connect', fromNodeId: g.fromNodeId } : { kind: 'reconnect', edgeId: g.edgeId, end: g.end };
    return canDrop ? canDrop(plain, nodeId) : true;
  };

  // The window listeners must always see the latest props and state without being re-attached mid-drag.
  const latestRef = useRef({ gesture, onConnect, onReconnect });
  latestRef.current = { gesture, onConnect, onReconnect };
  const gestureActive = gesture !== null;

  useEffect(() => {
    if (!gestureActive) return;

    /** Tracks the pointer so the line being drawn follows it. */
    const onMove = (e: PointerEvent) => {
      const svg = svgRef.current;
      const point = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
      if (point) setGesture((g) => (g ? { ...g, pointer: point } : g));
      setHoverTargetId(nodeIdAtClientPoint(e.clientX, e.clientY));
    };
    /** Ends the gesture, connecting to the node under the pointer if there is one. Null means it was cancelled. */
    const finish = (e: PointerEvent | null) => {
      const { gesture: g, onConnect: connect, onReconnect: reconnect } = latestRef.current;
      const targetId = e ? nodeIdAtClientPoint(e.clientX, e.clientY) : null;
      setGesture(null);
      setHoverTargetId(null);
      if (!g || !targetId) return;
      if (g.kind === 'connect') connect(g.fromNodeId, targetId);
      else reconnect(g.edgeId, g.end, targetId);
    };
    const onUp = (e: PointerEvent) => finish(e);
    const onCancel = () => finish(null);
    /** Cancels the gesture on Escape. */
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') finish(null);
    };

    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', onUp);
    window.addEventListener('pointercancel', onCancel);
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerup', onUp);
      window.removeEventListener('pointercancel', onCancel);
      window.removeEventListener('keydown', onKey);
    };
  }, [gestureActive]);

  /** Begins drawing a new connection out of a node. */
  const startConnect = (nodeId: string, e: ReactPointerEvent<SVGGElement>) => {
    const svg = e.currentTarget.ownerSVGElement;
    const pointer = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!pointer) return;
    onGestureStart?.();
    setGesture({ kind: 'connect', fromNodeId: nodeId, pointer });
  };

  /** Begins moving one end of an existing connection to another node. */
  const startReconnect = (edgeId: string, end: 'from' | 'to', e: ReactPointerEvent<SVGGElement>) => {
    const edge = edges.find((ed) => ed.id === edgeId);
    const svg = e.currentTarget.ownerSVGElement;
    const pointer = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!edge || !pointer) return;
    onGestureStart?.();
    setGesture({ kind: 'reconnect', edgeId, end, fixedNodeId: end === 'from' ? edge.to : edge.from, pointer });
  };

  /**
   * The rubber band for the active gesture: a straight dashed line from start to arrow tip, or null. It is
   * transient feedback, not a final edge, so it is not routed; it ends in an arrowhead like a real edge does.
   *
   * Steps:
   * 1. Connect: from the source's out-port to the pointer. Reconnect: dragging the target end goes fixed source to pointer; dragging the source end goes pointer to fixed target.
   * 2. The arrowhead sits on the end point (`arrowheadFor`), and the line stops at its base.
   */
  const rubberBandShape = (): { path: string; arrow: string } | null => {
    if (!gesture) return null;
    let start: Point;
    let end: Point;
    if (gesture.kind === 'connect') {
      const from = nodesById.get(gesture.fromNodeId);
      if (!from) return null;
      const offset = computeOutPortOffset(from.shape, direction);
      start = { x: from.position.x + offset.x, y: from.position.y + offset.y };
      end = gesture.pointer;
    } else {
      const fixed = nodesById.get(gesture.fixedNodeId);
      if (!fixed) return null;
      const anchor = computeBoundaryPoint(fixed.position, fixed.shape, gesture.pointer);
      // Dragging a 'from' end draws pointer -> fixed target; the arrow end stays at the target.
      start = gesture.end === 'to' ? anchor : gesture.pointer;
      end = gesture.end === 'to' ? gesture.pointer : anchor;
    }
    const arrow = arrowheadFor([start, end]);
    const length = Math.hypot(end.x - start.x, end.y - start.y);
    const stop = length > ARROW_LENGTH ? { x: end.x - arrow.direction.x * ARROW_LENGTH, y: end.y - arrow.direction.y * ARROW_LENGTH } : end;
    return { path: `M ${start.x} ${start.y} L ${stop.x} ${stop.y}`, arrow: arrow.points };
  };

  /** Starts a marquee on a press of empty canvas. */
  const handleBackgroundPointerDown = (e: ReactPointerEvent<SVGRectElement>) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    const svg = e.currentTarget.ownerSVGElement;
    const start = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!start) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    setMarquee({ start, current: start, startClientX: e.clientX, startClientY: e.clientY, additive: e.shiftKey || e.ctrlKey || e.metaKey, moved: false });
  };

  /** Grows the marquee with the pointer. */
  const handleBackgroundPointerMove = (e: ReactPointerEvent<SVGRectElement>) => {
    if (!marquee) return;
    const svg = e.currentTarget.ownerSVGElement;
    const current = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!current) return;
    const moved = marquee.moved || Math.hypot(e.clientX - marquee.startClientX, e.clientY - marquee.startClientY) >= MARQUEE_THRESHOLD_PX;
    setMarquee({ ...marquee, current, moved });
  };

  /** Finishes a marquee selection, or treats a plain click on empty canvas as clearing the selection. */
  const handleBackgroundPointerUp = (e: ReactPointerEvent<SVGRectElement>) => {
    const m = marquee;
    setMarquee(null);
    if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
    if (!m) return;
    if (!m.moved) {
      // Modified clicks leave the selection alone: a missed Shift-click should not wipe a built multi-selection.
      if (!m.additive) onClearSelection();
      return;
    }
    onSetNodeSelection(nodesInRect(positions, rectFromPoints(m.start, m.current)), m.additive);
  };

  const marqueeRect: Rect | null = marquee?.moved ? rectFromPoints(marquee.start, marquee.current) : null;
  const rubberBand = rubberBandShape();
  const content = { ...computeContentSize(positions) };
  content.width = Math.max(content.width, lineExtent.width);
  content.height = Math.max(content.height, lineExtent.height);
  for (const b of frameBounds.values()) {
    content.width = Math.max(content.width, b.x + b.width + 40);
    content.height = Math.max(content.height, b.y + b.height + 40);
  }
  const contentWidth = viewport && zoom > 0 ? Math.max(content.width, viewport.width / zoom) : content.width;
  const contentHeight = viewport && zoom > 0 ? Math.max(content.height, viewport.height / zoom) : content.height;

  return (
    <svg
      ref={svgRef}
      role="img"
      aria-label={ariaLabel}
      viewBox={`0 0 ${contentWidth} ${contentHeight}`}
      width={contentWidth * zoom}
      height={contentHeight * zoom}
      className={className}
      style={{ overflow: 'visible', display: showDots ? 'block' : undefined }}
      data-testid={testId}
    >
      {defs && <defs>{defs}</defs>}

      {showDots && <DotGrid width={contentWidth} height={contentHeight} color={dotColor} />}

      {/* Empty-canvas hit target: first in paint order so every node and edge sits above it. */}
      <rect
        x={0}
        y={0}
        width={contentWidth}
        height={contentHeight}
        fill="transparent"
        data-testid="canvas-background"
        onPointerDown={readOnly ? undefined : handleBackgroundPointerDown}
        onPointerMove={readOnly ? undefined : handleBackgroundPointerMove}
        onPointerUp={readOnly ? undefined : handleBackgroundPointerUp}
        onPointerCancel={readOnly ? undefined : () => setMarquee(null)}
        onClick={readOnly ? onClearSelection : undefined}
      />

      {/* Frame areas sit above the empty-canvas target and below every edge and node; their area takes no pointer events. Outer frames first so inner ones draw over them. */}
      {[...view.frames]
        .sort((a, b) => b.memberNodeIds.length - a.memberNodeIds.length)
        .map((frame) => {
          const bounds = frameBounds.get(frame.id);
          return bounds ? <FlowFrame key={frame.id} frame={frame} bounds={bounds} part="area" onSelectOwner={onSelectFrameOwner} onToggleCollapsed={onToggleFrame} /> : null;
        })}

      {edges.map((edge) => {
        const hops = hopsByEdge.get(edge.id);
        const from = nodesById.get(edge.from);
        const to = nodesById.get(edge.to);
        if (!from || !to) return null;
        return (
          <FlowEdge
            key={edge.id}
            edge={edge}
            from={{ position: from.position, shape: from.shape }}
            to={{ position: to.position, shape: to.shape }}
            direction={direction}
            style={edgeStyle(edge)}
            isSelected={selectedEdgeId === edge.id}
            onSelect={onSelectEdge}
            onReconnectStart={readOnly ? undefined : startReconnect}
            isBeingReconnected={gesture?.kind === 'reconnect' && gesture.edgeId === edge.id}
            className={edgeClassName}
            hops={hops}
          />
        );
      })}

      {/* Frame headers sit above the lines (a line into a body never strikes through the title or the progress text) and below the nodes. */}
      {[...view.frames]
        .sort((a, b) => b.memberNodeIds.length - a.memberNodeIds.length)
        .map((frame) => {
          const bounds = frameBounds.get(frame.id);
          return bounds ? <FlowFrame key={frame.id} frame={frame} bounds={bounds} part="header" onSelectOwner={onSelectFrameOwner} onToggleCollapsed={onToggleFrame} /> : null;
        })}

      {nodes.map((node) => (
        <FlowNodeFrame
          key={node.id}
          id={node.id}
          position={node.position}
          shape={node.shape}
          direction={direction}
          ariaLabel={node.ariaLabel}
          selected={selectedNodeIds.has(node.id)}
          connectTarget={gesture !== null && hoverTargetId === node.id && isValidDrop(gesture, node.id)}
          readOnly={readOnly}
          className={[nodeClassName, node.className].filter(Boolean).join(' ') || undefined}
          attributes={node.attributes}
          renderContent={renderNode}
          onSelect={onSelectNode}
          onDragStart={handleDragStart}
          onDragEnd={handleDragEnd}
          onPositionChange={handlePositionChange}
          onConnectStart={startConnect}
        />
      ))}

      {rubberBand && (
        <g pointerEvents="none">
          <path d={rubberBand.path} fill="none" stroke="var(--flow-accent, #2563eb)" strokeWidth={2} strokeDasharray="6 4" data-testid="rubber-band" />
          <polygon points={rubberBand.arrow} fill="var(--flow-accent, #2563eb)" stroke="var(--flow-accent, #2563eb)" strokeWidth={1} strokeLinejoin="round" data-testid="rubber-band-arrow" />
        </g>
      )}

      {marqueeRect && (
        <rect
          x={marqueeRect.x}
          y={marqueeRect.y}
          width={marqueeRect.width}
          height={marqueeRect.height}
          fill="var(--flow-accent-tint, #dbeafe)"
          fillOpacity={0.5}
          stroke="var(--flow-accent, #2563eb)"
          strokeWidth={1}
          strokeDasharray="4 2"
          pointerEvents="none"
          data-testid="marquee"
        />
      )}

      {children}
    </svg>
  );
}
