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

import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { GraphNode } from '../../domain/types';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './layout';

/** Props for one rendered node. */
export interface NodeShapeProps {
  readonly node: GraphNode;
  readonly definition: INodeTypeDefinition | undefined;
  readonly position: NodePosition;
  readonly isStart: boolean;
  readonly isSelected: boolean;
  readonly hasBlockingIssue: boolean;
  readonly onSelect: (nodeId: string) => void;
  /** Added 2026-10-30 (Workflow Studio UX pass): opens the inline "add next step" popover
   * anchored to this node - see AddNextNodeMenu.tsx's own header for why this replaces the old
   * modal-palette + separate connect-mode flow. */
  readonly onRequestAddNext: (nodeId: string) => void;
}

/**
 * Renders one node as an SVG group.
 *
 * Steps:
 * 1. Pick the shape per BPMN convention: a diamond "gateway" for "decision", a circle "event" for
 *    "control" (terminal/start-end), and an elevated rounded-rect "task card" (with a drop shadow
 *    and a category-icon badge) for everything else - "human" gets the accent-tint treatment atlas
 *    §02 established for HITL nodes, "action" the plain surface/ink treatment.
 * 2. Render the node's display name, its type definition's own subLabel if any (e.g. the HITL
 *    sublabel), and a small "START" badge when this is the graph's designated start node.
 * 3. A selected node gets a visible accent focus ring (also reachable via keyboard - this SVG
 *    group is a real, labeled, tabbable button semantically, via role="button"/tabIndex/onKeyDown,
 *    not a mouse-only click target).
 */
export function NodeShape({ node, definition, position, isStart, isSelected, hasBlockingIssue, onSelect, onRequestAddNext }: NodeShapeProps) {
  const category = definition?.category ?? 'action';
  const isDecision = category === 'decision';
  const isHuman = category === 'human';
  const isTerminal = category === 'control';
  const isTaskCard = !isDecision && !isTerminal;

  const fillClass = isHuman ? 'fill-accent-tint' : 'fill-surface';
  const strokeClass = isHuman ? 'stroke-accent' : hasBlockingIssue ? 'stroke-danger' : 'stroke-ink';
  const strokeWidth = isTerminal ? 2 : 1;

  const label = node.displayName ?? node.nodeId;
  const subLabel = definition?.subLabel;

  const handleActivate = () => onSelect(node.nodeId);

  return (
    <g
      role="button"
      tabIndex={0}
      aria-label={`${label} node (${definition?.displayName ?? node.nodeType})${isStart ? ', start node' : ''}`}
      aria-pressed={isSelected}
      data-node-id={node.nodeId}
      data-testid={`node-${node.nodeId}`}
      onClick={handleActivate}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          handleActivate();
        }
      }}
      className="studio-node-enter group cursor-pointer focus:outline-none"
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

      {/* The "add next step" affordance - invisible until the node is hovered/focused, per
          Flowable's own convention of only showing authoring chrome near the element the author is
          actually looking at, not cluttering every node on the canvas at once. */}
      <g
        role="button"
        tabIndex={0}
        aria-label={`Add a step after ${label}`}
        data-testid={`node-add-next-${node.nodeId}`}
        className="opacity-0 transition-opacity duration-150 group-hover:opacity-100 group-focus-within:opacity-100 focus:opacity-100"
        transform={`translate(${NODE_WIDTH}, ${NODE_HEIGHT / 2})`}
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
      >
        <circle r={9} className="fill-accent" />
        <path d="M-4,0 L4,0 M0,-4 L0,4" className="stroke-surface" strokeWidth={1.75} strokeLinecap="round" />
      </g>
    </g>
  );
}
