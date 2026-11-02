// File: GraphCanvas.tsx
// The real graph-authoring canvas: an SVG rendering every node/edge in the live document (via
// layout.ts's pure, graph-derived positions), supporting click-to-select, a two-click "connect
// mode" to author an edge (click a source node, then Toolbar's "Connect" toggle, then click a
// target node), and - added 2026-11-01 per the user's own explicit request, reversing this file's
// own prior "click-based, not drag" decision - free-form pointer drag-to-reposition (see
// NodeShape.tsx's own header for the drag mechanics and how a genuine click is told apart from a
// drag gesture). Every ORIGINAL interaction (click/Enter/Space to select, Tab to focus, the inline
// "+" add-next-step popover, the two-click connect flow) still goes through the exact same
// handlers a keyboard-only user already relied on; drag is a strictly ADDITIONAL, mouse/touch-only
// affordance layered on top, so nothing a keyboard user could do before is weaker or different now.
//
// Zoom (added 2026-11-01, per the user's own request "how can we zoom in and out") is now owned by
// the parent (WorkflowStudioPage.tsx) rather than this file - fixing a real reported bug: the old
// zoom control bar lived INSIDE this component's own `relative` wrapper div, which is itself a
// child of the parent's `overflow-auto` SCROLL container; since that wrapper div is only as tall
// as the un-zoomed layout box (not the zoomed/overflowing SVG content), the whole bar scrolled
// away with the canvas instead of staying pinned to the visible viewport corner. The fix: the
// parent's own scroll container is `relative` and renders the zoom bar as GraphCanvas's own
// SIBLING, pinned to THAT box (the real, non-scrolling viewport) - this file only needs the
// current `zoom` VALUE (for sizing its own rendered width/height), never the setters/JSX for the
// bar itself.
import { useEffect, useMemo, useState } from 'react';
import { findCycles } from '../../domain/validation/cycles';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { AddNextNodeMenu } from './AddNextNodeMenu';
import { EdgeLine } from './EdgeLine';
import { computeLayout, mergeWithPositionOverrides, prunePositionOverrides, type LayoutDirection, type NodePosition } from './layout';
import { categoryToShapeKind } from './nodeBoundary';
import { NodeShape } from './NodeShape';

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
  /** The current zoom factor (1 = 100%) - owned and changed by the parent now, see this file's own
   * header for why the control bar itself moved to WorkflowStudioPage.tsx. */
  readonly zoom: number;
  /** An opaque identity for "which document session is this" - in practice WorkflowStudioPage's
   * own `workflowId` (or '' for a not-yet-saved session). Used ONLY to know when a wholesale
   * DIFFERENT workflow has just been loaded, so this file's own manual drag-position overrides
   * (below) reset back to the auto layout - this file has no other reason to care what a
   * "workflow id" even means, it is purely a reset signal, never displayed or sent anywhere. */
  readonly graphInstanceKey: string;
}

/**
 * Renders the full graph as an SVG canvas.
 *
 * Steps:
 * 1. Compute node positions (layout.ts) and cycle membership (validation/cycles.ts) fresh from
 *    the current graph document on every render - both are pure functions of `graph`, so there is
 *    no separate layout/cycle state that could drift from the document undo/redo governs.
 * 2. Layer the author's own manual drag overrides (added 2026-11-01, see layout.ts's own
 *    mergeWithPositionOverrides) on top of that auto layout - a SESSION-LOCAL `Map<nodeId,
 *    NodePosition>`, never part of WorkflowGraph/autosave, exactly like `zoom`/WorkflowStudioPage's
 *    `layoutDirection` already are and for the same reason (no second source of truth for something
 *    the graph document doesn't model at all). It resets wholesale when `graphInstanceKey` or
 *    `direction` changes (a different workflow loaded, or the flow axes themselves swapped - either
 *    way, old x/y overrides are no longer meaningful), and prunes per-node whenever a dragged node
 *    is removed from the graph.
 * 3. For each edge, determine whether it is a cycle member and, among cycle members, whether it is
 *    specifically the loop-CLOSING edge (points to a node at an equal-or-shallower position along
 *    the current flow direction than its source) - EdgeLine.tsx uses this to decide the curved
 *    "retry loop" rendering.
 * 4. Size the SVG's viewBox to the graph's own natural, UNSCALED content size (including any
 *    dragged-out node, so a manual drag never gets clipped off the scrollable area) - the rendered
 *    width/height are that content size times the `zoom` prop, so content only ever changes size on
 *    the author's own zoom action. The parent container (WorkflowStudioPage.tsx's `overflow-auto`
 *    wrapper) scrolls/pans natively once the zoomed content is larger than the visible area - no
 *    custom drag/pan code needed, and it stays fully keyboard-accessible (Tab-focusing an
 *    off-screen node scrolls it into view for free).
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
  zoom,
  graphInstanceKey,
}: GraphCanvasProps) {
  const autoPositions = useMemo(() => computeLayout(graph, direction), [graph, direction]);
  const cycles = useMemo(() => findCycles(graph), [graph]);
  const nodesById = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n])), [graph]);
  const [addMenuForNodeId, setAddMenuForNodeId] = useState<string | null>(null);

  // The author's own manual drag overrides - see this function's own Steps comment (2) above.
  const [positionOverrides, setPositionOverrides] = useState<ReadonlyMap<string, NodePosition>>(new Map());

  // Wholesale reset: a different workflow was loaded, or the flow direction itself flipped (the
  // old x/y pairs would otherwise land in the wrong axis entirely).
  useEffect(() => {
    setPositionOverrides(new Map());
  }, [graphInstanceKey, direction]);

  // Per-node reset: drop any override whose node no longer exists (REMOVE_NODE, or an UNDO past
  // the ADD that created it) - see layout.ts's own prunePositionOverrides doc comment.
  useEffect(() => {
    const currentNodeIds = new Set(graph.nodes.map((n) => n.nodeId));
    setPositionOverrides((prev) => prunePositionOverrides(prev, currentNodeIds));
  }, [graph]);

  const positions = useMemo(() => mergeWithPositionOverrides(autoPositions, positionOverrides), [autoPositions, positionOverrides]);

  /** Live-updates one node's position while it's being dragged - see NodeShape.tsx's own header
   * for why there is no separate "commit" step; this override map IS the node's live position. */
  const handleNodePositionChange = (nodeId: string, position: NodePosition) => {
    setPositionOverrides((prev) => {
      const next = new Map(prev);
      next.set(nodeId, position);
      return next;
    });
  };

  /** The shape EdgeLine must connect to for a given node id - mirrors NodeShape.tsx's own category branching, see nodeBoundary.ts. */
  const shapeKindFor = (nodeId: string) => categoryToShapeKind(nodeTypes.get(nodesById.get(nodeId)?.nodeType ?? '')?.category);

  const contentWidth = Math.max(400, ...Array.from(positions.values()).map((p) => p.x + 260));
  const contentHeight = Math.max(300, ...Array.from(positions.values()).map((p) => p.y + 140));

  return (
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
            onPositionChange={handleNodePositionChange}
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
  );
}
