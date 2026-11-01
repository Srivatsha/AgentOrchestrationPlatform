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
import { computeLayout } from './layout';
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
}

/**
 * Renders the full graph as an SVG canvas.
 *
 * Steps:
 * 1. Compute node positions (layout.ts) and cycle membership (validation/cycles.ts) fresh from
 *    the current graph document on every render - both are pure functions of `graph`, so there is
 *    no separate layout/cycle state that could drift from the document undo/redo governs.
 * 2. For each edge, determine whether it is a cycle member and, among cycle members, whether it is
 *    specifically the loop-CLOSING edge (points to a node at an equal-or-shallower layout column
 *    than its source) - EdgeLine.tsx uses this to decide the curved "retry loop" rendering.
 * 3. Size the SVG viewBox to fit every node's computed position with a margin, so the diagram is
 *    never clipped regardless of graph size.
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
}: GraphCanvasProps) {
  const positions = useMemo(() => computeLayout(graph), [graph]);
  const cycles = useMemo(() => findCycles(graph), [graph]);
  const nodesById = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n])), [graph]);
  const [addMenuForNodeId, setAddMenuForNodeId] = useState<string | null>(null);

  /** The shape EdgeLine must connect to for a given node id - mirrors NodeShape.tsx's own category branching, see nodeBoundary.ts. */
  const shapeKindFor = (nodeId: string) => categoryToShapeKind(nodeTypes.get(nodesById.get(nodeId)?.nodeType ?? '')?.category);

  const maxX = Math.max(400, ...Array.from(positions.values()).map((p) => p.x + 260));
  const maxY = Math.max(300, ...Array.from(positions.values()).map((p) => p.y + 140));

  return (
    <svg
      role="img"
      aria-label="Workflow graph canvas"
      viewBox={`0 0 ${maxX} ${maxY}`}
      className="w-full h-full overflow-visible bg-bg"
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
        const isLoopClose = isCycleMember && toPosition.x <= fromPosition.x;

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
  );
}
