// File: GraphCanvas.tsx
// The real graph-authoring canvas: an SVG rendering every node/edge in the live document, supporting
// click-to-select, a two-click "connect mode" to author an edge (click a source node, then Toolbar's
// "Connect" toggle, then click a target node), free-form pointer drag-to-reposition (2026-11-01, see
// NodeShape.tsx's header), and - added 2026-11-01 in the canvas-interaction pass - multi-select,
// marquee selection, group drag, drag-to-connect and edge reconnect. Every pointer gesture is a
// strictly ADDITIONAL path layered on handlers a keyboard-only user already had (Enter/Space select,
// Tab focus, the "+" popover, Connect mode, and now arrow-key nudge / Ctrl+A via
// useStudioKeyboardShortcuts), so nothing keyboard users could do before is weaker now.
//
// What this component owns vs. does not (2026-11-01 refactor): it used to compute positions and hold
// the drag-override map itself. Both moved to useCanvasLayout (state/), because keyboard nudge,
// paste and persistence also need them. GraphCanvas now receives the EFFECTIVE `positions` as a
// prop and reports intent upward (onMoveNodes, onSelectNode, onConnectNodes, ...); it keeps only
// transient gesture state (marquee box, rubber-band line, open "+" popover) that nothing else cares
// about. Graph edits go through the page's dispatch, so connect/reconnect are normal undo steps.
//
// Zoom is owned by the parent (WorkflowStudioPage.tsx); this file only needs the zoom VALUE to size
// the SVG. The parent's non-scrolling outer box hosts the zoom bar/minimap/search so they stay
// pinned to the visible viewport rather than scrolling away with the content.
// Updated 2026-11-11 (build-run-visualizer): optional `readOnly`, `runOverlay` and `takenEdgeIds` props let the run
// detail page draw a run on this same canvas. Read-only drops drag, connect, reconnect, the "+" menu and the marquee
// (a background click still clears the selection); pan (scroll), zoom and selection are the parent's and still work.
// Studio passes none of them and behaves exactly as before.
// Updated 2026-11-08 (build-console-design-system): the node drop-shadow colour comes from the ink token instead of a literal hex.

import { useEffect, useMemo, useRef, useState } from 'react';
import { findCycles } from '../../domain/validation/cycles';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { planConnect, planReconnect } from '../../state/graphSelectionOps';
import { AddNextNodeMenu } from './AddNextNodeMenu';
import { computeContentSize, nodesInRect, rectFromPoints, translatePositions, type Rect } from './canvasGeometry';
import { EdgeLine } from './EdgeLine';
import type { RunNodeOverlay } from '../../domain/runs/runOverlay';
import type { LayoutDirection, NodePosition } from './layout';
import { categoryToShapeKind, computeBoundaryPoint, computeOutPortOffset, type Point } from './nodeBoundary';
import { NodeShape } from './NodeShape';
import { clientToSvgPoint, nodeIdAtClientPoint } from './svgCoordinates';

/** CSS pixels a background press must travel before it counts as a marquee drag rather than a click on empty canvas. */
const MARQUEE_THRESHOLD_PX = 4;

/** Props for the canvas. */
export interface GraphCanvasProps {
  readonly graph: WorkflowGraph;
  readonly nodeTypes: NodeTypeRegistry;
  /** Effective position of every node (auto layout + hand-placed), from useCanvasLayout. */
  readonly positions: ReadonlyMap<string, NodePosition>;
  /** Every selected node (the primary one, which drives the property editor, is just the page's choice among them). */
  readonly selectedNodeIds: ReadonlySet<string>;
  readonly selectedEdgeId: string | null;
  readonly nodeIdsWithBlockingIssues: ReadonlySet<string>;
  /** A node was clicked / activated. `additive` (Shift/Ctrl/Cmd) toggles it in the selection. */
  readonly onSelectNode: (nodeId: string, additive: boolean) => void;
  readonly onSelectEdge: (edgeId: string) => void;
  /** Sets the node selection directly (marquee result, or a drag starting on an unselected node). `additive` unions with the current selection. */
  readonly onSetNodeSelection: (nodeIds: readonly string[], additive: boolean) => void;
  /** Empty canvas was clicked: clear node and edge selection. */
  readonly onClearSelection: () => void;
  /** Called when the author picks a type from the inline "add next step" popover opened from a node. */
  readonly onAddNextNode: (fromNodeId: string, typeId: string) => void;
  /** Drag-to-connect finished on a valid target (never a self-edge or duplicate - checked here too). */
  readonly onConnectNodes: (fromNodeId: string, toNodeId: string) => void;
  /** An edge end was dragged onto a different node. */
  readonly onReconnectEdge: (edgeId: string, end: 'from' | 'to', newNodeId: string) => void;
  /** Hand-placed positions changed (drag). */
  readonly onMoveNodes: (updates: ReadonlyMap<string, NodePosition>) => void;
  /** Which way the graph's main flow reads. */
  readonly direction: LayoutDirection;
  /** The current zoom factor (1 = 100%). */
  readonly zoom: number;
  /** Read-only mode (run visualizer): no editing gestures; selection still works. Default false. */
  readonly readOnly?: boolean;
  /** Run visualizer: how each node is drawn for the run being watched. Absent in Studio. */
  readonly runOverlay?: ReadonlyMap<string, RunNodeOverlay>;
  /** Run visualizer: ids of the edges the run travelled; every other edge is drawn as not taken. Present only with `runOverlay`. */
  readonly takenEdgeIds?: ReadonlySet<string>;
}

/** A drag-to-connect or edge-reconnect gesture in progress. */
type ConnectGesture =
  | { readonly kind: 'connect'; readonly fromNodeId: string; readonly pointer: Point }
  | { readonly kind: 'reconnect'; readonly edgeId: string; readonly end: 'from' | 'to'; readonly fixedNodeId: string; readonly pointer: Point };

/** A marquee box-select in progress (SVG user-space corners; client start kept to measure the click-vs-drag threshold in real pixels). */
interface MarqueeState {
  readonly start: Point;
  readonly current: Point;
  readonly startClientX: number;
  readonly startClientY: number;
  readonly additive: boolean;
  readonly moved: boolean;
}

/**
 * Renders the full graph as an SVG canvas.
 *
 * Steps:
 * 1. Compute cycle membership fresh from the graph (pure function of `graph`, so no separate cycle
 *    state to drift from what undo/redo governs). Positions arrive as a prop.
 * 2. For each edge decide cycle-member / loop-closing (points backward along the flow axis) so
 *    EdgeLine.tsx can draw the retry-loop curve; selected edges get reconnect handles.
 * 3. Render a transparent background rect FIRST (so empty-canvas presses have a target): a click
 *    clears selection, a drag draws a marquee and selects every node it touches (Shift/Ctrl adds).
 * 4. Dragging a node: if it is already selected the whole selection moves by the same (clamped)
 *    delta; otherwise it becomes the sole selection and moves alone. Group moves are reported as one
 *    onMoveNodes map per pointer-move.
 * 5. Drag from a node's port, or from a selected edge's end handle: track the pointer on `window`
 *    (the gesture leaves the SVG), draw a dashed rubber band, highlight a valid drop node, and on
 *    release hand the result upward. Escape cancels.
 * 6. Size the viewBox to the content (computeContentSize) times `zoom`; the parent's overflow-auto
 *    wrapper scrolls natively.
 */
export function GraphCanvas({
  graph,
  nodeTypes,
  positions,
  selectedNodeIds,
  selectedEdgeId,
  nodeIdsWithBlockingIssues,
  onSelectNode,
  onSelectEdge,
  onSetNodeSelection,
  onClearSelection,
  onAddNextNode,
  onConnectNodes,
  onReconnectEdge,
  onMoveNodes,
  direction,
  zoom,
  readOnly = false,
  runOverlay,
  takenEdgeIds,
}: GraphCanvasProps) {
  const svgRef = useRef<SVGSVGElement>(null);
  const cycles = useMemo(() => findCycles(graph), [graph]);
  const nodesById = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n])), [graph]);
  const [addMenuForNodeId, setAddMenuForNodeId] = useState<string | null>(null);
  const [gesture, setGesture] = useState<ConnectGesture | null>(null);
  const [hoverTargetId, setHoverTargetId] = useState<string | null>(null);
  const [marquee, setMarquee] = useState<MarqueeState | null>(null);

  /** The shape EdgeLine must connect to for a given node id - mirrors NodeShape.tsx's own category branching, see nodeBoundary.ts. */
  const shapeKindFor = (nodeId: string) => categoryToShapeKind(nodeTypes.get(nodesById.get(nodeId)?.nodeType ?? '')?.category);

  // --- group drag -------------------------------------------------------------------------------
  /** Start positions of every node moving in the current drag, captured when the drag begins. */
  const dragStartsRef = useRef<ReadonlyMap<string, NodePosition> | null>(null);

  /** Remembers where a node drag began, so multi-selection moves together and the drag can be saved as one layout change. */
  const handleDragStart = (nodeId: string) => {
    const movingIds = selectedNodeIds.has(nodeId) ? Array.from(selectedNodeIds) : [nodeId];
    if (!selectedNodeIds.has(nodeId)) {
      onSetNodeSelection([nodeId], false);
    }
    const starts = new Map<string, NodePosition>();
    for (const id of movingIds) {
      const p = positions.get(id);
      if (p) starts.set(id, p);
    }
    dragStartsRef.current = starts;
  };

  /** Moves a dragged node live, without saving, because a save per pointer move would flood the server. */
  const handlePositionChange = (nodeId: string, position: NodePosition) => {
    const starts = dragStartsRef.current;
    const anchorStart = starts?.get(nodeId);
    if (!starts || !anchorStart) {
      onMoveNodes(new Map([[nodeId, position]]));
      return;
    }
    onMoveNodes(translatePositions(starts, starts.keys(), position.x - anchorStart.x, position.y - anchorStart.y));
  };

  /** Saves the layout once, when the drag ends. */
  const handleDragEnd = () => {
    dragStartsRef.current = null;
  };

  // --- drag-to-connect / reconnect --------------------------------------------------------------
  /** Whether dropping the current gesture on `nodeId` would create a legal edge (no self-edge, no duplicate). */
  const isValidDrop = (g: ConnectGesture, nodeId: string): boolean =>
    g.kind === 'connect' ? planConnect(graph, g.fromNodeId, nodeId) !== null : planReconnect(graph, g.edgeId, g.end, nodeId) !== null;

  // The window listeners must always see the latest props/state without being re-attached mid-drag.
  const latestRef = useRef({ gesture, graph, onConnectNodes, onReconnectEdge });
  latestRef.current = { gesture, graph, onConnectNodes, onReconnectEdge };
  const gestureActive = gesture !== null;

  useEffect(() => {
    if (!gestureActive) return;

    /** Tracks the pointer so the connection being drawn follows it. */
    const onMove = (e: PointerEvent) => {
      const svg = svgRef.current;
      const point = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
      if (point) setGesture((g) => (g ? { ...g, pointer: point } : g));
      setHoverTargetId(nodeIdAtClientPoint(e.clientX, e.clientY));
    };
    /** Ends a connection drag, connecting to the node under the pointer if there is one. Null means it was cancelled. */
    const finish = (e: PointerEvent | null) => {
      const { gesture: g, onConnectNodes: connect, onReconnectEdge: reconnect } = latestRef.current;
      const targetId = e ? nodeIdAtClientPoint(e.clientX, e.clientY) : null;
      setGesture(null);
      setHoverTargetId(null);
      if (!g || !targetId) return;
      if (g.kind === 'connect') {
        connect(g.fromNodeId, targetId);
      } else {
        reconnect(g.edgeId, g.end, targetId);
      }
    };
    const onUp = (e: PointerEvent) => finish(e);
    const onCancel = () => finish(null);
    /** Cancels a connection drag on Escape. */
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
  const startConnect = (nodeId: string, e: React.PointerEvent<SVGGElement>) => {
    const svg = e.currentTarget.ownerSVGElement;
    const pointer = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!pointer) return;
    setAddMenuForNodeId(null);
    setGesture({ kind: 'connect', fromNodeId: nodeId, pointer });
  };

  /** Begins moving one end of an existing connection to another node. */
  const startReconnect = (edgeId: string, end: 'from' | 'to', e: React.PointerEvent<SVGGElement>) => {
    const edge = graph.edges.find((ed) => ed.edgeId === edgeId);
    const svg = e.currentTarget.ownerSVGElement;
    const pointer = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!edge || !pointer) return;
    setAddMenuForNodeId(null);
    setGesture({ kind: 'reconnect', edgeId, end, fixedNodeId: end === 'from' ? edge.toNodeId : edge.fromNodeId, pointer });
  };

  /** The rubber-band path for the active gesture, or null. A straight dashed line: it is transient feedback, not a final edge. */
  const rubberBandPath = (): string | null => {
    if (!gesture) return null;
    if (gesture.kind === 'connect') {
      const from = positions.get(gesture.fromNodeId);
      if (!from) return null;
      const offset = computeOutPortOffset(shapeKindFor(gesture.fromNodeId), direction);
      return `M ${from.x + offset.x} ${from.y + offset.y} L ${gesture.pointer.x} ${gesture.pointer.y}`;
    }
    const fixed = positions.get(gesture.fixedNodeId);
    if (!fixed) return null;
    const anchor = computeBoundaryPoint(fixed, shapeKindFor(gesture.fixedNodeId), gesture.pointer);
    // Arrowhead always at the target end: dragging a 'from' end draws pointer -> fixed target.
    return gesture.end === 'to'
      ? `M ${anchor.x} ${anchor.y} L ${gesture.pointer.x} ${gesture.pointer.y}`
      : `M ${gesture.pointer.x} ${gesture.pointer.y} L ${anchor.x} ${anchor.y}`;
  };

  // --- marquee ---------------------------------------------------------------------------------
  const handleBackgroundPointerDown = (e: React.PointerEvent<SVGRectElement>) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    const svg = e.currentTarget.ownerSVGElement;
    const start = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!start) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    setMarquee({ start, current: start, startClientX: e.clientX, startClientY: e.clientY, additive: e.shiftKey || e.ctrlKey || e.metaKey, moved: false });
  };

  /** Grows the marquee selection rectangle with the pointer. */
  const handleBackgroundPointerMove = (e: React.PointerEvent<SVGRectElement>) => {
    if (!marquee) return;
    const svg = e.currentTarget.ownerSVGElement;
    const current = svg ? clientToSvgPoint(svg, e.clientX, e.clientY) : null;
    if (!current) return;
    const moved = marquee.moved || Math.hypot(e.clientX - marquee.startClientX, e.clientY - marquee.startClientY) >= MARQUEE_THRESHOLD_PX;
    setMarquee({ ...marquee, current, moved });
  };

  /** Finishes a marquee selection, or treats a plain click on empty canvas as clearing the selection. */
  const handleBackgroundPointerUp = (e: React.PointerEvent<SVGRectElement>) => {
    const m = marquee;
    setMarquee(null);
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    if (!m) return;
    if (!m.moved) {
      // A plain click on empty canvas. Modified clicks leave the selection alone (a missed
      // Shift-click should not wipe a carefully built multi-selection).
      if (!m.additive) onClearSelection();
      return;
    }
    onSetNodeSelection(nodesInRect(positions, rectFromPoints(m.start, m.current)), m.additive);
  };

  const marqueeRect: Rect | null = marquee?.moved ? rectFromPoints(marquee.start, marquee.current) : null;
  const rubberBand = rubberBandPath();
  const { width: contentWidth, height: contentHeight } = computeContentSize(positions);

  return (
    <svg
      ref={svgRef}
      role="img"
      aria-label={readOnly ? "Run graph canvas (read-only)" : "Workflow graph canvas"}
      viewBox={`0 0 ${contentWidth} ${contentHeight}`}
      width={contentWidth * zoom}
      height={contentHeight * zoom}
      className="overflow-visible bg-bg"
      data-testid="graph-canvas"
    >
      <defs>
        <marker id="studio-arrowhead" markerWidth="8" markerHeight="8" refX="6" refY="4" orient="auto">
          <path d="M0,0 L8,4 L0,8 z" className="fill-ink-soft" />
        </marker>
        <marker id="studio-arrowhead-accent" markerWidth="8" markerHeight="8" refX="6" refY="4" orient="auto">
          <path d="M0,0 L8,4 L0,8 z" className="fill-accent" />
        </marker>
        {/* BPMN/Flowable-style elevated task cards: a soft drop shadow shared by every node shape, per <filter> rather than re-declared inline on each. */}
        <filter id="studio-node-shadow" x="-20%" y="-20%" width="140%" height="140%">
          <feDropShadow dx="0" dy="1" stdDeviation="2" style={{ floodColor: 'var(--color-ink)' }} floodOpacity="0.18" />
        </filter>
      </defs>

      {/* Empty-canvas hit target: first in paint order so every node/edge sits above it. */}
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

      {graph.edges.map((edge) => {
        const fromPosition = positions.get(edge.fromNodeId);
        const toPosition = positions.get(edge.toNodeId);
        if (!fromPosition || !toPosition) {
          return null;
        }
        const owningCycle = cycles.find((c) => c.has(edge.fromNodeId) && c.has(edge.toNodeId));
        const isCycleMember = owningCycle !== undefined;
        // "Closes the loop" means it points BACKWARD along whichever axis the flow actually reads
        // along - x in "horizontal" direction, y in "vertical" (see layout.ts's own LayoutDirection).
        const isLoopClose =
          isCycleMember && (direction === 'horizontal' ? toPosition.x <= fromPosition.x : toPosition.y <= fromPosition.y);

        return (
          <EdgeLine
            key={edge.edgeId}
            edgeId={edge.edgeId}
            conditionType={edge.conditionType}
            fromPosition={fromPosition}
            toPosition={toPosition}
            fromShapeKind={shapeKindFor(edge.fromNodeId)}
            toShapeKind={shapeKindFor(edge.toNodeId)}
            isCycleMember={isCycleMember}
            isLoopClose={isLoopClose}
            direction={direction}
            isSelected={selectedEdgeId === edge.edgeId}
            onSelect={onSelectEdge}
            onReconnectStart={readOnly ? undefined : startReconnect}
            runState={takenEdgeIds ? (takenEdgeIds.has(edge.edgeId) ? 'taken' : 'untaken') : undefined}
            isBeingReconnected={gesture?.kind === 'reconnect' && gesture.edgeId === edge.edgeId}
          />
        );
      })}

      {graph.nodes.map((node) => {
        const position = positions.get(node.nodeId);
        if (!position) {
          return null;
        }
        return (
          <NodeShape
            key={node.nodeId}
            node={node}
            definition={nodeTypes.get(node.nodeType)}
            position={position}
            direction={direction}
            isStart={node.nodeId === graph.startNodeId}
            isSelected={selectedNodeIds.has(node.nodeId)}
            isConnectTarget={gesture !== null && hoverTargetId === node.nodeId && isValidDrop(gesture, node.nodeId)}
            hasBlockingIssue={nodeIdsWithBlockingIssues.has(node.nodeId)}
            onSelect={onSelectNode}
            onRequestAddNext={(nodeId) => setAddMenuForNodeId(nodeId)}
            onPositionChange={handlePositionChange}
            onDragStart={handleDragStart}
            onDragEnd={handleDragEnd}
            onConnectStart={startConnect}
            readOnly={readOnly}
            runOverlay={runOverlay?.get(node.nodeId)}
          />
        );
      })}

      {rubberBand && (
        <path
          d={rubberBand}
          fill="none"
          className="stroke-accent"
          strokeWidth={2}
          strokeDasharray="6 4"
          markerEnd="url(#studio-arrowhead-accent)"
          pointerEvents="none"
          data-testid="rubber-band"
        />
      )}

      {marqueeRect && (
        <rect
          x={marqueeRect.x}
          y={marqueeRect.y}
          width={marqueeRect.width}
          height={marqueeRect.height}
          className="fill-accent-tint stroke-accent"
          fillOpacity={0.5}
          strokeWidth={1}
          strokeDasharray="4 2"
          pointerEvents="none"
          data-testid="marquee"
        />
      )}

      {!readOnly && addMenuForNodeId &&
        (() => {
          const anchorPosition = positions.get(addMenuForNodeId);
          if (!anchorPosition) {
            return null;
          }
          return (
            <AddNextNodeMenu
              anchorPosition={anchorPosition}
              nodeTypes={nodeTypes}
              onClose={() => setAddMenuForNodeId(null)}
              onSelectType={(typeId) => {
                onAddNextNode(addMenuForNodeId, typeId);
                setAddMenuForNodeId(null);
              }}
            />
          );
        })()}
    </svg>
  );
}
