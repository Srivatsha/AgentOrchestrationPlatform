// File: GraphCanvas.tsx
// The real graph-authoring canvas: an SVG rendering every node/edge in the live document, supporting
// click-to-select, a two-click "connect mode" to author an edge (click a source node, then Toolbar's
// "Connect" toggle, then click a target node), free-form pointer drag-to-reposition (2026-11-01),
// multi-select, marquee selection, group drag, drag-to-connect and edge reconnect (2026-11-01,
// canvas-interaction pass). Every pointer gesture is a strictly ADDITIONAL path layered on handlers a
// keyboard-only user already had (Enter/Space select, Tab focus, the "+" popover, Connect mode, and
// arrow-key nudge / Ctrl+A via useStudioKeyboardShortcuts), so nothing keyboard users could do before is weaker.
//
// What this component owns vs. does not: positions and the drag-override map live in useCanvasLayout (state/),
// because keyboard nudge, paste and persistence also need them. GraphCanvas receives the EFFECTIVE `positions`
// as a prop and reports intent upward (onMoveNodes, onSelectNode, onConnectNodes, ...). Graph edits go through
// the page's dispatch, so connect/reconnect are normal undo steps. Zoom is owned by the parent
// (WorkflowStudioPage.tsx); this file only needs the zoom VALUE to size the SVG.
//
// Updated 2026-11-11 (build-run-visualizer): optional `readOnly`, `runOverlay` and `takenEdgeIds` props let the run
// detail page draw a run on this same canvas. Read-only drops drag, connect, reconnect, the "+" menu and the marquee
// (a background click still clears the selection); pan (scroll), zoom and selection are the parent's and still work.
// Studio passes none of them and behaves exactly as before.
// Updated 2026-11-08 (build-console-design-system): the node drop-shadow colour comes from the ink token instead of a literal hex.
// Updated 2026-11-25 (build-canvas-connectors): the generic canvas (routing, right-angle edges, side ports, loops
// below the flow, dot grid, drag, marquee, connect and reconnect gestures, keyboard focus) moved into the
// reusable package frontend/packages/flow-canvas (imported as @flow-canvas). This file is now the Studio adapter:
// it maps the workflow graph to the package's nodes and edges, supplies the node renderer (NodeShape.tsx) and the
// edge style (edgeStyle.ts: plain-word labels, decision corners, fork/join trunks), says which connections are legal (planConnect / planReconnect), owns the "+" popover,
// and passes the Studio-only props through. The props of this component are unchanged, plus the optional `showDots`.

import { useMemo, useState } from 'react';
import { FlowCanvas, type FlowCanvasNode, type FlowEdgeData, type FlowGesture, type FlowNodeRenderContext } from '@flow-canvas';
import { findCycles } from '../../domain/validation/cycles';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { planConnect, planReconnect } from '../../state/graphSelectionOps';
import { AddNextNodeMenu } from './AddNextNodeMenu';
import { ALIGN_TOLERANCE, studioEdgeStyle, type StudioEdgeFacts } from './edgeStyle';
import { DECISION_TYPE_ID } from '../../domain/nodeTypes/decisionNodeType';
import { PARALLEL_JOIN_TYPE_ID } from '../../domain/nodeTypes/parallelJoinNodeType';
import { joinCaption } from './gatewayInfo';
import { formatDecisionRule } from './ruleText';
import { RUN_OVERLAY_LABEL, type RunNodeOverlay } from '../../domain/runs/runOverlay';
import type { LayoutDirection, NodePosition } from './layout';
import { shapeKindOf } from './nodeBoundary';
import { NodeShape } from './NodeShape';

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
  /** Draw the dot grid (Studio only; off in the run view). Default false. */
  readonly showDots?: boolean;
}

/** The node drop shadow shared by every node shape, declared once for the canvas's `<defs>`. */
const NODE_SHADOW_DEFS = (
  <filter id="studio-node-shadow" x="-20%" y="-20%" width="140%" height="140%">
    <feDropShadow dx="0" dy="1" stdDeviation="2" style={{ floodColor: 'var(--color-ink)' }} floodOpacity="0.18" />
  </filter>
);

/**
 * Renders the workflow graph on the flow canvas.
 *
 * Steps:
 * 1. Compute cycle membership fresh from the graph (pure function of `graph`, so no separate cycle
 *    state to drift from what undo/redo governs). Positions arrive as a prop.
 * 2. Map each node to a canvas node (outline from its type, screen-reader name, run-overlay attributes) and each
 *    edge to a canvas edge: it is loop-closing when it points BACKWARD along whichever axis the flow reads
 *    along (x in "horizontal", y in "vertical") and both ends sit in one cycle; the canvas routes it below the flow.
 * 3. Give the canvas the edge style (edgeStyle.ts), the node renderer (NodeShape) and the rule for a legal drop.
 * 4. Keep only the "+" popover state here; connect, reconnect, drag, marquee and selection gestures are the
 *    canvas's and are reported back through the props.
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
  showDots = false,
}: GraphCanvasProps) {
  const cycles = useMemo(() => findCycles(graph), [graph]);
  const nodesById = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n])), [graph]);
  const [addMenuForNodeId, setAddMenuForNodeId] = useState<string | null>(null);

  const canvasNodes = useMemo<FlowCanvasNode[]>(
    () =>
      graph.nodes.flatMap((node) => {
        const position = positions.get(node.nodeId);
        if (!position) return [];
        const definition = nodeTypes.get(node.nodeType);
        const overlay = runOverlay?.get(node.nodeId);
        const label = node.displayName ?? node.nodeId;
        const startNote = node.nodeId === graph.startNodeId ? ', start node' : '';
        const runNote = overlay ? `, run status: ${RUN_OVERLAY_LABEL[overlay]}` : '';
        const ruleNote = node.nodeType === DECISION_TYPE_ID ? `, rule: ${formatDecisionRule(node.properties).full}` : '';
        const joinNote = node.nodeType === PARALLEL_JOIN_TYPE_ID ? `, ${joinCaption(graph, node.nodeId, runOverlay).waits}` : '';
        return [
          {
            id: node.nodeId,
            position,
            shape: shapeKindOf(definition),
            ariaLabel: `${label} node (${definition?.displayName ?? node.nodeType})${startNote}${ruleNote}${joinNote}${runNote}`,
            className: overlay === 'not-reached' ? 'opacity-60' : undefined,
            attributes: { 'data-run-overlay': overlay },
          },
        ];
      }),
    [graph, nodeTypes, positions, runOverlay],
  );
  const joinCaptions = useMemo(
    () => new Map(graph.nodes.filter((n) => n.nodeType === PARALLEL_JOIN_TYPE_ID).map((n) => [n.nodeId, joinCaption(graph, n.nodeId, runOverlay)] as const)),
    [graph, runOverlay],
  );

  const { canvasEdges, edgeFacts } = useMemo(() => {
    const facts = new Map<string, Omit<StudioEdgeFacts, 'isSelected'>>();
    const list: FlowEdgeData[] = [];
    // Which decisions have their Yes target in line with them (then Yes, not No, takes the flow corner).
    const crossOf = (from: string, to: string) => {
      const a = positions.get(from);
      const b = positions.get(to);
      return a && b ? (direction === 'horizontal' ? b.y - a.y : b.x - a.x) : 0;
    };
    const yesInLineBySource = new Map<string, boolean>();
    for (const edge of graph.edges) {
      if (edge.conditionType === 'OnSuccess' && nodesById.get(edge.fromNodeId)?.nodeType === DECISION_TYPE_ID) {
        yesInLineBySource.set(edge.fromNodeId, (yesInLineBySource.get(edge.fromNodeId) ?? false) || Math.abs(crossOf(edge.fromNodeId, edge.toNodeId)) < ALIGN_TOLERANCE);
      }
    }
    for (const edge of graph.edges) {
      const fromPosition = positions.get(edge.fromNodeId);
      const toPosition = positions.get(edge.toNodeId);
      if (!fromPosition || !toPosition) continue;
      const isCycleMember = cycles.some((c) => c.has(edge.fromNodeId) && c.has(edge.toNodeId));
      const isLoopClose = isCycleMember && (direction === 'horizontal' ? toPosition.x <= fromPosition.x : toPosition.y <= fromPosition.y);
      facts.set(edge.edgeId, {
        edge,
        isCycleMember,
        isLoopClose,
        sourceTypeId: nodesById.get(edge.fromNodeId)?.nodeType,
        targetTypeId: nodesById.get(edge.toNodeId)?.nodeType,
        direction,
        crossOffset: direction === 'horizontal' ? toPosition.y - fromPosition.y : toPosition.x - fromPosition.x,
        yesInLine: yesInLineBySource.get(edge.fromNodeId) ?? true,
      });
      list.push({
        id: edge.edgeId,
        from: edge.fromNodeId,
        to: edge.toNodeId,
        loop: isLoopClose,
        runState: takenEdgeIds ? (takenEdgeIds.has(edge.edgeId) ? 'taken' : 'untaken') : undefined,
      });
    }
    return { canvasEdges: list, edgeFacts: facts };
  }, [graph, nodesById, positions, cycles, direction, takenEdgeIds]);

  /** Studio's look for one canvas edge (see edgeStyle.ts). */
  const edgeStyle = (edge: FlowEdgeData) => {
    const facts = edgeFacts.get(edge.id);
    return facts ? studioEdgeStyle({ ...facts, isSelected: selectedEdgeId === edge.id }, edge.runState) : {};
  };

  /** Draws one node's body (NodeShape) inside the canvas's node frame. */
  const renderNode = (context: FlowNodeRenderContext) => {
    const node = nodesById.get(context.id);
    if (!node) return null;
    return (
      <NodeShape
        node={node}
        definition={nodeTypes.get(node.nodeType)}
        isStart={node.nodeId === graph.startNodeId}
        isSelected={context.selected}
        hasBlockingIssue={nodeIdsWithBlockingIssues.has(node.nodeId)}
        direction={direction}
        isConnectTarget={context.connectTarget}
        port={context.port}
        hovered={context.hovered}
        focused={context.focused}
        onRequestAddNext={(nodeId) => setAddMenuForNodeId(nodeId)}
        readOnly={readOnly}
        runOverlay={runOverlay?.get(node.nodeId)}
        joinCaption={joinCaptions.get(node.nodeId)}
      />
    );
  };

  /** Whether dropping the gesture on `nodeId` would create a legal edge (no self-edge, no duplicate). */
  const canDrop = (gesture: FlowGesture, nodeId: string): boolean =>
    gesture.kind === 'connect' ? planConnect(graph, gesture.fromNodeId, nodeId) !== null : planReconnect(graph, gesture.edgeId, gesture.end, nodeId) !== null;

  const menuAnchor = addMenuForNodeId ? positions.get(addMenuForNodeId) : undefined;

  return (
    <FlowCanvas
      nodes={canvasNodes}
      edges={canvasEdges}
      direction={direction}
      zoom={zoom}
      selectedNodeIds={selectedNodeIds}
      selectedEdgeId={selectedEdgeId}
      renderNode={renderNode}
      edgeStyle={edgeStyle}
      canDrop={canDrop}
      onSelectNode={onSelectNode}
      onSelectEdge={onSelectEdge}
      onSetNodeSelection={onSetNodeSelection}
      onClearSelection={onClearSelection}
      onConnect={onConnectNodes}
      onReconnect={onReconnectEdge}
      onMoveNodes={onMoveNodes}
      onGestureStart={() => setAddMenuForNodeId(null)}
      readOnly={readOnly}
      showDots={showDots}
      dotColor="var(--color-ink-muted)"
      defs={NODE_SHADOW_DEFS}
      ariaLabel={readOnly ? 'Run graph canvas (read-only)' : 'Workflow graph canvas'}
      testId="graph-canvas"
      className={readOnly ? "bg-surface" : "bg-bg"}
      nodeClassName="studio-node-enter"
      edgeClassName="studio-edge-enter"
    >
      {!readOnly && addMenuForNodeId && menuAnchor && (
        <AddNextNodeMenu
          anchorPosition={menuAnchor}
          nodeTypes={nodeTypes}
          onClose={() => setAddMenuForNodeId(null)}
          onSelectType={(typeId) => {
            onAddNextNode(addMenuForNodeId, typeId);
            setAddMenuForNodeId(null);
          }}
        />
      )}
    </FlowCanvas>
  );
}
