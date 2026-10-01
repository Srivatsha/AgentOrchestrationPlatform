// File: NodeShape.tsx
// Renders one graph node on the canvas, shaped and colored by its INodeTypeDefinition category -
// this is where this chunk's own AX requirement actually lands: the Human Approval node gets an
// accent-tint fill / accent stroke and the literal sublabel "HITL wait — pauses the run"
// (atlas §02's own visual language, reused verbatim rather than invented), a decision node is
// drawn as a diamond (matching atlas §02's polygon), and a terminal node gets a heavier stroke
// (atlas §02 draws both terminals with stroke-width="2" where every other node is stroke-width 1).
// Every color/spacing value here comes from a Tailwind utility backed by frontend/design-tokens/
// tokens.css - never a literal hex/px value.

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
}

/**
 * Renders one node as an SVG group.
 *
 * Steps:
 * 1. Pick the shape (diamond for "decision", rectangle otherwise) and the fill/stroke classes for
 *    its category - "human" gets the accent-tint treatment, "control" (terminal) gets a heavier
 *    stroke, everything else gets the plain surface/ink treatment atlas §02 uses for ordinary
 *    action nodes.
 * 2. Render the node's display name, its type definition's own subLabel if any (e.g. the HITL
 *    sublabel), and a small "START" badge when this is the graph's designated start node.
 * 3. A selected node gets a visible accent focus ring (also reachable via keyboard - this SVG
 *    group is a real, labeled, tabbable button semantically, via role="button"/tabIndex/onKeyDown,
 *    not a mouse-only click target).
 */
export function NodeShape({ node, definition, position, isStart, isSelected, hasBlockingIssue, onSelect }: NodeShapeProps) {
  const category = definition?.category ?? 'action';
  const isDecision = category === 'decision';
  const isHuman = category === 'human';
  const isTerminal = category === 'control';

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
      className="cursor-pointer focus:outline-none"
      transform={`translate(${position.x}, ${position.y})`}
    >
      {isDecision ? (
        <polygon
          points={`${NODE_WIDTH / 2},0 ${NODE_WIDTH},${NODE_HEIGHT / 2} ${NODE_WIDTH / 2},${NODE_HEIGHT} 0,${NODE_HEIGHT / 2}`}
          className={`${fillClass} ${strokeClass}`}
          strokeWidth={strokeWidth}
        />
      ) : (
        <rect width={NODE_WIDTH} height={NODE_HEIGHT} rx={10} className={`${fillClass} ${strokeClass}`} strokeWidth={strokeWidth} />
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
    </g>
  );
}
