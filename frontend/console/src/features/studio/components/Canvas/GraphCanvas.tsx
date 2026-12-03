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
// Updated 2026-11-28 (build-studio-loop-frame): each For Each is drawn as a frame (the package's generic FlowFrame) around its
// body steps. Frames and the three loop lines are DERIVED from the graph on every render (domain/loops/loopMembership.ts), never
// stored; collapse is local view state. A For Each moves with its body; releasing a loose step inside a frame, or a body step
// outside its frame, is reported through onDropIntoLoop / onDragOutOfLoop (the page applies the edit as one undo step). The run
// page passes `loopProgress` to show "Row n of m" and the per-step pills.
// Updated 2026-11-29 (run page loop frame fix): a For Each's exit line is routed around its frame (a bypass lane) so it no longer
// cuts through the body; the frame bounds come from the package's computeFrameBounds, the one calculation Studio and the run page share.

import { useMemo, useState } from 'react';
import { FlowCanvas, computeFrameBounds, type FlowFrameData, type FlowCanvasNode, type FlowEdgeData, type FlowGesture, type FlowNodeRenderContext } from '@flow-canvas';
import { findCycles } from '../../domain/validation/cycles';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import { loopWordsFor } from '../../domain/loops/loopWording';
import type { LoopProgress } from '../../domain/runs/loopProgress';
import { decideFrameDrop } from './frameDrop';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';
import { planConnect, planReconnect } from '../../state/graphSelectionOps';
import { AddNextNodeMenu } from './AddNextNodeMenu';
import { ALIGN_TOLERANCE, sharedInputEdgeIds, studioEdgeStyle, type LoopRole, type StudioEdgeFacts } from './edgeStyle';
import { DECISION_TYPE_ID } from '../../domain/nodeTypes/decisionNodeType';
import { ROUTER_FALLBACK_KEY, ROUTER_LINES_KEY, ROUTER_TYPE_ID, readRouterEntries } from '../../domain/nodeTypes/routerRules';
import { PARALLEL_JOIN_TYPE_ID } from '../../domain/nodeTypes/parallelJoinNodeType';
import { joinCaption } from './gatewayInfo';
import { formatDecisionRule, formatRouterSummary } from './ruleText';
import { RUN_OVERLAY_LABEL, type RunNodeOverlay } from '../../domain/runs/runOverlay';
import type { LayoutDirection, NodePosition } from './layout';
import { shapeKindOf } from './nodeBoundary';
import { NodeShape } from './NodeShape';
import { entryViaFor, exitLaneFor, loopBackClearanceFor } from './loopFrameGeometry';
import { terminalCaptionLayout } from './nodeText';
import { isTerminalDefinition } from '../../domain/nodeTypes/terminalNodeType';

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
  /** Run visualizer: progress of each For Each by loop node id (frame progress line and per-step pills). */
  readonly loopProgress?: ReadonlyMap<string, LoopProgress>;
  /** A loose step was released inside this For Each's frame: wire it in. */
  readonly onDropIntoLoop?: (loopNodeId: string, nodeId: string) => void;
  /** A body step was released outside this For Each's frame: take it out of the loop. */
  readonly onDragOutOfLoop?: (loopNodeId: string, nodeId: string) => void;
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
  loopProgress,
  onDropIntoLoop,
  onDragOutOfLoop,
}: GraphCanvasProps) {
  const cycles = useMemo(() => findCycles(graph), [graph]);
  const nodesById = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n])), [graph]);
  const [addMenuForNodeId, setAddMenuForNodeId] = useState<string | null>(null);
  /** For Each nodes whose frame is collapsed to one box (view state only; never saved). */
  const [collapsedLoops, setCollapsedLoops] = useState<ReadonlySet<string>>(new Set());
  const memberships = useMemo(() => deriveLoopMemberships(graph), [graph]);

  /** One frame per For Each that has a position: title, source line and {{item}} chip from the loop's words, the run progress when watching a run. */
  const frames = useMemo<FlowFrameData[]>(
    () =>
      memberships
        .filter((m) => positions.has(m.loopNodeId))
        .map((m) => {
          const words = loopWordsFor(graph, m.loopNodeId);
          const progress = loopProgress?.get(m.loopNodeId);
          return {
            id: m.loopNodeId,
            variant: 'loop' as const,
            ownerNodeId: m.loopNodeId,
            memberNodeIds: m.memberIds,
            collapsed: collapsedLoops.has(m.loopNodeId),
            header: { title: words.title, subtitle: words.subtitle, chips: [words.chip] },
            emptyHint: readOnly ? undefined : 'Drop steps here',
            progress: progress ? { value: progress.done, max: progress.total, text: progress.text } : undefined,
            ariaLabel: `${words.title} frame: ${words.subtitle}`,
          };
        }),
    [memberships, positions, graph, loopProgress, collapsedLoops, readOnly],
  );
  /** The lines that belong to a For Each, by edge id: into the body, back from the last body step, out of the loop. */
  const loopRoles = useMemo(() => {
    const roles = new Map<string, { role: LoopRole; loopNodeId: string }>();
    for (const m of memberships) {
      for (const e of graph.edges) {
        if (e.fromNodeId === m.loopNodeId && e.conditionType === 'OnSuccess' && m.bodyEntryId === e.toNodeId) roles.set(e.edgeId, { role: 'body-entry', loopNodeId: m.loopNodeId });
      }
      for (const e of m.loopBackEdges) roles.set(e.edgeId, { role: 'loop-back', loopNodeId: m.loopNodeId });
      for (const e of m.exitEdges) if (!roles.has(e.edgeId)) roles.set(e.edgeId, { role: 'exit', loopNodeId: m.loopNodeId });
    }
    return roles;
  }, [memberships, graph]);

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
        const ruleNote = node.nodeType === DECISION_TYPE_ID ? `, rule: ${formatDecisionRule(node.properties).full}` : node.nodeType === ROUTER_TYPE_ID ? `, ${formatRouterSummary(node.properties).full}` : '';
        const joinNote = node.nodeType === PARALLEL_JOIN_TYPE_ID ? `, ${joinCaption(graph, node.nodeId, runOverlay).waits}` : '';
        return [
          {
            id: node.nodeId,
            position,
            shape: shapeKindOf(definition),
            ariaLabel: `${label} node (${definition?.displayName ?? node.nodeType})${startNote}${ruleNote}${joinNote}${runNote}`,
            className: overlay === 'not-reached' ? 'opacity-60' : undefined,
            attributes: { 'data-run-overlay': overlay },
            // A terminal's caption sits outside its circle: lines route around it, words keep off it and the canvas is sized to hold it.
            clearBoxes: isTerminalDefinition(definition) ? [terminalCaptionLayout(label, direction).box] : undefined,
          },
        ];
      }),
    [graph, nodeTypes, positions, runOverlay, direction],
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
    // The lines of every Router, by the connection each is drawn on: the name its author gave it and whether it is the fallback.
    const routerLines = new Map<string, { name: string; fallback: boolean }>();
    for (const node of graph.nodes) {
      if (node.nodeType !== ROUTER_TYPE_ID) continue;
      const fallbackName = (node.properties[ROUTER_FALLBACK_KEY] ?? '').trim();
      for (const entry of readRouterEntries(node.properties[ROUTER_LINES_KEY])) {
        if (entry.name.trim() !== '') routerLines.set(entry.edgeId, { name: entry.name, fallback: fallbackName !== '' && entry.name === fallbackName });
      }
    }
    // The frame each For Each draws, so its exit line can run around it instead of through its body (same bounds the canvas draws).
    const frameRects = computeFrameBounds(frames, positions, direction);
    // Forward lines that share a target and a condition merge into one trunk above the target.
    const merging = sharedInputEdgeIds(
      graph.edges.flatMap((edge) => {
        const a = positions.get(edge.fromNodeId);
        const b = positions.get(edge.toNodeId);
        if (!a || !b) return [];
        const cyc = cycles.some((c) => c.has(edge.fromNodeId) && c.has(edge.toNodeId));
        return [{ id: edge.edgeId, to: edge.toNodeId, conditionType: edge.conditionType, loopClose: cyc && (direction === 'horizontal' ? b.x <= a.x : b.y <= a.y) }];
      }),
    );
    for (const edge of graph.edges) {
      const fromPosition = positions.get(edge.fromNodeId);
      const toPosition = positions.get(edge.toNodeId);
      if (!fromPosition || !toPosition) continue;
      const isCycleMember = cycles.some((c) => c.has(edge.fromNodeId) && c.has(edge.toNodeId));
      const loopRole = loopRoles.get(edge.edgeId);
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
        loopRole: loopRole?.role,
        loopWords: loopRole ? loopWordsFor(graph, loopRole.loopNodeId) : undefined,
        sharedInput: merging.has(edge.edgeId),
        routerLine: nodesById.get(edge.fromNodeId)?.nodeType === ROUTER_TYPE_ID ? routerLines.get(edge.edgeId) : undefined,
      });
      // The exit line of an open For Each with a body leaves round the frame, in its own lane: over it (horizontal flow) or well to its right (vertical flow).
      const exitFrame = loopRole?.role === 'exit' ? frames.find((f) => f.id === loopRole.loopNodeId && !f.collapsed && f.memberNodeIds.length > 0) : undefined;
      const exitRect = exitFrame ? frameRects.get(exitFrame.id) : undefined;
      const bypass = exitRect ? { lane: exitLaneFor(direction, exitRect) } : undefined;
      // The line into the body (vertical flow) leaves the For Each's bottom, runs down a lane just right of the frame and enters the frame below the header band, so it never crosses the title or progress bar.
      const entryFrame = loopRole?.role === 'body-entry' ? frames.find((f) => f.id === loopRole.loopNodeId && !f.collapsed && f.memberNodeIds.length > 0) : undefined;
      const entryRect = entryFrame ? frameRects.get(entryFrame.id) : undefined;
      const via = entryRect ? entryViaFor(direction, fromPosition, toPosition, entryRect) : undefined;
      list.push({
        id: edge.edgeId,
        from: edge.fromNodeId,
        to: edge.toNodeId,
        loop: isLoopClose,
        bypass,
        via,
        loopClearance: loopRole?.role === 'loop-back' ? loopBackClearanceFor(direction) : undefined,
        runState: takenEdgeIds ? (takenEdgeIds.has(edge.edgeId) ? 'taken' : 'untaken') : undefined,
      });
    }
    return { canvasEdges: list, edgeFacts: facts };
  }, [graph, nodesById, positions, cycles, direction, takenEdgeIds, loopRoles, frames]);

  /** Studio's look for one canvas edge (see edgeStyle.ts). */
  const edgeStyle = (edge: FlowEdgeData) => {
    const facts = edgeFacts.get(edge.id);
    return facts ? studioEdgeStyle({ ...facts, isSelected: selectedEdgeId === edge.id }, edge.runState) : {};
  };

  /** The line under a node: a collapsed For Each says how many steps it holds; a body step in a run shows its "k of m done" pill. */
  const captionFor = (nodeId: string): string | undefined => {
    const collapsed = memberships.find((m) => m.loopNodeId === nodeId && collapsedLoops.has(nodeId));
    if (collapsed) return `${collapsed.memberIds.length} ${collapsed.memberIds.length === 1 ? 'step' : 'steps'} inside`;
    for (const progress of loopProgress?.values() ?? []) {
      const pill = progress.stepPills.get(nodeId);
      if (pill) return pill;
    }
    return undefined;
  };

  /** Toggles one frame between its full area and a single box. */
  const toggleFrame = (loopNodeId: string) =>
    setCollapsedLoops((prev) => {
      const next = new Set(prev);
      if (!next.delete(loopNodeId)) next.add(loopNodeId);
      return next;
    });

  /** A drag finished: when one loose step lands in a frame it joins the loop, when one body step lands outside its frame it leaves. */
  const handleDragEnd = (movedIds: readonly string[]) => {
    if (readOnly || movedIds.length !== 1) return;
    const drop = decideFrameDrop(frames, positions, direction, movedIds[0]);
    if (drop?.kind === 'into') onDropIntoLoop?.(drop.loopNodeId, movedIds[0]);
    else if (drop?.kind === 'out') onDragOutOfLoop?.(drop.loopNodeId, movedIds[0]);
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
        caption={captionFor(node.nodeId)}
        captionBesideLine={collapsedLoops.has(node.nodeId)}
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
      frames={frames}
      onSelectFrameOwner={(ownerId, additive) => onSelectNode(ownerId, additive)}
      onToggleFrame={toggleFrame}
      moveWith={readOnly ? undefined : (nodeId) => memberships.find((m) => m.loopNodeId === nodeId)?.memberIds ?? []}
      onDragEnd={handleDragEnd}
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
