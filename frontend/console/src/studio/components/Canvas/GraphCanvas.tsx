// File: GraphCanvas.tsx
// The real graph-authoring canvas: an SVG rendering every node/edge in the live document (via
// layout.ts's pure, graph-derived positions), supporting click-to-select and a two-click
// "connect mode" to author an edge (click a source node, then Toolbar's "Connect" toggle, then
// click a target node) - deliberately a click-based interaction model rather than free-form drag,
// so every interaction is exercised identically by a real pointer AND a real keyboard user
// (Enter/Space activates the same onSelect handler a click does - see NodeShape/EdgeLine's own
// role="button"/tabIndex wiring), and so this chunk's own component tests can exercise the exact
// same code path real usage does via @testing-library/react's fireEvent.click, without simulating
// multi-step drag gestures jsdom cannot faithfully reproduce anyway.

import { useMemo, useState } from 'react';
import { findCycles } from '../../domain/validation/cycles';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { AddNextNodeMenu } from './AddNextNodeMenu';
import { EdgeLine } from './EdgeLine';
import { computeLayout, type LayoutDirection } from './layout';
import { categoryToShapeKind } from './nodeBoundary';
import { NodeShape } from './NodeShape';

/** Zoom bounds and step - added 2026-11-01 per the user's own request ("how can we zoom in and
 * out"). 40% to 200%, in 10-point steps, which keeps every step readable without overshooting into
 * unusably tiny/huge territory. */
const MIN_ZOOM = 0.4;
const MAX_ZOOM = 2;
const ZOOM_STEP = 0.1;
const DEFAULT_ZOOM = 1;

/** Props for the canvas. */
export interface GraphCanvasProps {
  readonly graph: WorkflowGraph;
  readonly nodeTypes: NodeTypeRegistry;
  readonly selectedNodeId: string | null;
  readonly selectedEdgeId: string | null;
  readonly nodeIdsWithBlockingIssues: ReadonlySet<string>;
  readonly onSelectNode: (nodeId: string) => void;
  readonly onSelectEdge: (edgeId: string) => void;
  /** Added 2026-10-30 (Workflow Studio UX pass): called when the author picks a type from the
   * inline "add next step" popover opened from a node - see AddNextNodeMenu.tsx's own header. */
  readonly onAddNextNode: (fromNodeId: string, typeId: string) => void;
  /** Which way the graph's main flow reads - added 2026-11-01, see layout.ts's own LayoutDirection doc comment. */
  readonly direction: LayoutDirection;
}

/**
 * Renders the full graph as an SVG canvas.
 *
 * Steps:
 * 1. Compute node positions (layout.ts) and cycle membership (validation/cycles.ts) fresh from
 *    the current graph document on every render - both are pure functions of `graph`, so there is
 *    no separate layout/cycle state that could drift from the document undo/redo governs.
 * 2. For each edge, determine whether it is a cycle member and, among cycle members, whether it is
 *    specifically the loop-CLOSING edge (points to a node at an equal-or-shallower position along
 *    the current flow direction than its source) - EdgeLine.tsx uses this to decide the curved
 *    "retry loop" rendering.
 * 3. Size the SVG's viewBox to the graph's own natural, UNSCALED content size - added 2026-11-01,
 *    fixing a real reported bug: this used to also be the element's rendered CSS size, so a bigger
 *    graph meant a bigger viewBox mapped onto the SAME physical container, silently shrinking every
 *    node and all its text as the graph grew. Now the rendered width/height are the content size
 *    times the explicit `zoom` state below, so content only ever changes size on the author's own
 *    zoom action - never automatically as a side effect of adding nodes. The parent container
 *    (WorkflowStudioPage.tsx's `overflow-auto` wrapper) scrolls/pans natively once the zoomed
 *    content is larger than the visible area - no custom drag/pan code needed, and it stays fully
 *    keyboard-accessible (Tab-focusing an off-screen node scrolls it into view for free).
 */
export function GraphCanvas({
  graph,
  nodeTypes,
  selectedNodeId,
  selectedEdgeId,
  nodeIdsWithBlockingIssues,
  onSelectNode,
  onSelectEdge,
  onAddNextNode,
  direction,
}: GraphCanvasProps) {
  const positions = useMemo(() => computeLayout(graph, direction), [graph, direction]);
  const cycles = useMemo(() => findCycles(graph), [graph]);
  const nodesById = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n])), [graph]);
  const [addMenuForNodeId, setAddMenuForNodeId] = useState<string | null>(null);
  const [zoom, setZoom] = useState(DEFAULT_ZOOM);

  /** The shape EdgeLine must connect to for a given node id - mirrors NodeShape.tsx's own category branching, see nodeBoundary.ts. */
  const shapeKindFor = (nodeId: string) => categoryToShapeKind(nodeTypes.get(nodesById.get(nodeId)?.nodeType ?? '')?.category);

  const contentWidth = Math.max(400, ...Array.from(positions.values()).map((p) => p.x + 260));
  const contentHeight = Math.max(300, ...Array.from(positions.values()).map((p) => p.y + 140));

  const zoomIn = () => setZoom((z) => Math.min(MAX_ZOOM, Math.round((z + ZOOM_STEP) * 100) / 100));
  const zoomOut = () => setZoom((z) => Math.max(MIN_ZOOM, Math.round((z - ZOOM_STEP) * 100) / 100));
  const resetZoom = () => setZoom(DEFAULT_ZOOM);

  return (
    <div className="relative w-full h-full">
      <svg
        role="img"
        aria-label="Workflow graph canvas"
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
        {/* BPMN/Flowable-style elevated task cards: a soft drop shadow shared by every node shape, per <filter> rather than re-declared inline on each. */}
        <filter id="studio-node-shadow" x="-20%" y="-20%" width="140%" height="140%">
          <feDropShadow dx="0" dy="1" stdDeviation="2" floodColor="#1A2733" floodOpacity="0.18" />
        </filter>
      </defs>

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
            isStart={node.nodeId === graph.startNodeId}
            isSelected={selectedNodeId === node.nodeId}
            hasBlockingIssue={nodeIdsWithBlockingIssues.has(node.nodeId)}
            onSelect={onSelectNode}
            onRequestAddNext={(nodeId) => setAddMenuForNodeId(nodeId)}
          />
        );
      })}

      {addMenuForNodeId &&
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

      {/* Zoom controls - added 2026-11-01 per the user's own request ("how can we zoom in and
          out"). Floating over the bottom-right corner of the canvas, matching the convention most
          diagramming tools (Figma, Miro, draw.io) use, so it stays reachable regardless of scroll
          position without taking a permanent slot in StudioToolbar. */}
      <div className="absolute bottom-3 right-3 flex items-center gap-1 rounded-md border border-border bg-surface p-1 shadow-sm">
        <button
          type="button"
          onClick={zoomOut}
          disabled={zoom <= MIN_ZOOM}
          aria-label="Zoom out"
          title="Zoom out"
          className="flex h-7 w-7 items-center justify-center rounded-sm text-sm text-ink hover:bg-surface-2 disabled:opacity-40"
        >
          −
        </button>
        <button
          type="button"
          onClick={resetZoom}
          aria-label="Reset zoom to 100%"
          title="Reset zoom"
          className="min-w-[3.5rem] rounded-sm px-1.5 py-1 text-xs text-ink-soft hover:bg-surface-2"
        >
          {Math.round(zoom * 100)}%
        </button>
        <button
          type="button"
          onClick={zoomIn}
          disabled={zoom >= MAX_ZOOM}
          aria-label="Zoom in"
          title="Zoom in"
          className="flex h-7 w-7 items-center justify-center rounded-sm text-sm text-ink hover:bg-surface-2 disabled:opacity-40"
        >
          +
        </button>
      </div>
    </div>
  );
}
