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
// Seam with the flow-canvas package (build-canvas-connectors, 2026-11-25): everything about a node that is not
// what it looks like - the focusable group, click and keyboard selection, pointer drag, the hover connection
// port, the drop-target state - moved into the package's FlowNodeFrame. This file is now only the node's BODY,
// drawn in node-local coordinates and handed to the canvas as its render function (see GraphCanvas.tsx): shape,
// colours, icon badge, labels, the START tag, the run overlay ring and badge, the selection ring, and the Studio
// "+" add-next affordance (which is Studio's: it opens Studio's node-type popover).
//
// Pass B of build-canvas-connectors (2026-11-25): a decision shows its rule (ruleText.ts, "Set a rule" when
// unfinished, full text in a tooltip) under its name; a parallel fork or join is drawn as a neutral gateway
// diamond with a plus (distinct from the amber decision diamond), and a join also shows "waits for all N"
// and, in run view, "k of N finished" under it (gatewayInfo.ts).

// Updated 2026-11-29 (canvas readability fix): every word is fitted by nodeText.ts so it never leaves the node (a card title wraps to 2 lines
// then an ellipsis, a decision's words sit inside the diamond, an end node's caption is drawn outside its circle), and the full text is each
// line's tooltip.

import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { GraphNode } from '../../domain/types';
import { RUN_OVERLAY_LABEL, type RunNodeOverlay } from '../../domain/runs/runOverlay';
import { RUN_BADGE } from './runBadgeStyle';
import { NodeTypeIcon } from './nodeTypeIcons';
import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection } from './layout';
import type { Point } from '@flow-canvas';
import { isTerminalDefinition } from '../../domain/nodeTypes/terminalNodeType';
import { isParallelGateway, type JoinCaption } from './gatewayInfo';
import { formatDecisionRule, formatRouterSummary } from './ruleText';
import { ROUTER_TYPE_ID } from '../../domain/nodeTypes/routerRules';
import { captionPlacement } from './loopFrameGeometry';
import { cardTextLayout, decisionTextLayout, gatewayTextLayout, terminalCaptionLayout } from './nodeText';

/** How far beyond the connection port the "+" add-next affordance sits, in SVG units (horizontal flow). */
const ADD_NEXT_GAP = 24;

/** Props for one rendered node body. */
export interface NodeShapeProps {
  readonly node: GraphNode;
  readonly definition: INodeTypeDefinition | undefined;
  readonly isStart: boolean;
  readonly isSelected: boolean;
  readonly hasBlockingIssue: boolean;
  /** The canvas's flow direction - decides which side the "+" sits on. */
  readonly direction: LayoutDirection;
  /** True while this node is the highlighted valid drop target of a drag-to-connect / edge-reconnect gesture. */
  readonly isConnectTarget: boolean;
  /** Where the connection port sits (node-local), from the canvas. */
  readonly port: Point;
  /** The pointer is over the node: the "+" shows. */
  readonly hovered: boolean;
  /** Keyboard focus is inside the node: the "+" shows. */
  readonly focused: boolean;
  /** Opens the inline "add next step" popover anchored to this node - see AddNextNodeMenu.tsx. */
  readonly onRequestAddNext: (nodeId: string) => void;
  /** Read-only mode (run visualizer): no "+". */
  readonly readOnly?: boolean;
  /** How this node is drawn for a run being watched; absent in Studio's editing canvas. */
  readonly runOverlay?: RunNodeOverlay;
  /** A parallel join's "waits for all N" (and, in run view, "k of N finished") text; absent on every other node. */
  readonly joinCaption?: JoinCaption;
  /** A short line under the node: a body step's "5 of 8 done" in a run, or "3 steps inside" on a collapsed For Each. */
  readonly caption?: string;
  /** True under a collapsed For Each: its exit line leaves the bottom port, so the caption sits left of that line (the run page always does this). */
  readonly captionBesideLine?: boolean;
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
 * Renders one node's body (everything inside the canvas's node frame).
 *
 * Steps:
 * 1. Pick the shape per BPMN convention: a diamond "gateway" for "decision", a circle "event" for
 *    the terminal type, and an elevated rounded-rect "task card" (with a drop shadow and a
 *    category-icon badge) for everything else - color comes from pickNodeColors above.
 * 2. Render the node's display name, its type definition's own subLabel if any (e.g. the HITL
 *    sublabel), and a small "START" badge when this is the graph's designated start node.
 * 3. A selected node gets a visible accent ring; the run overlay (when present) draws its own ring and badge.
 * 4. Unless read-only, draw the "+" add-next affordance one step beyond the connection port; it shows
 *    while the node is hovered or focused.
 */
export function NodeShape({ node, definition, isStart, isSelected, hasBlockingIssue, direction, isConnectTarget, port, hovered, focused, onRequestAddNext, readOnly = false, runOverlay, joinCaption, caption, captionBesideLine = false }: NodeShapeProps) {
  const category = definition?.category ?? 'action';
  const isDecision = category === 'decision';
  const isGateway = isParallelGateway(node.nodeType);
  const isDiamond = isDecision || isGateway;
  const isHuman = category === 'human';
  const isTerminal = isTerminalDefinition(definition);
  const isTaskCard = !isDiamond && !isTerminal;
  // A decision shows its rule; a Router (also a diamond) shows how many lines it has, or what is still missing.
  const rule = isDecision ? (node.nodeType === ROUTER_TYPE_ID ? formatRouterSummary(node.properties) : formatDecisionRule(node.properties)) : undefined;

  const { fillClass, strokeClass } = pickNodeColors(category, isTerminal, node.properties, hasBlockingIssue);
  const strokeWidth = isTerminal ? 2 : 1;

  const label = node.displayName ?? node.nodeId;
  const subLabel = definition?.subLabelFor?.(node) ?? definition?.subLabel;

  // Horizontal: "+" continues past the port along the flow. Vertical: the port is on the bottom
  // edge, so "+" keeps its original right-edge spot (where AddNextNodeMenu's popover opens).
  const cardText = isTaskCard ? cardTextLayout(label, subLabel) : undefined;
  const decisionText = isDecision ? decisionTextLayout(label, rule?.text) : undefined;
  const gatewayText = isGateway ? gatewayTextLayout(label) : undefined;
  const captionText = isTerminal ? terminalCaptionLayout(label, direction) : undefined;
  const textLayout = { title: cardText?.title ?? decisionText?.title ?? (gatewayText ? [gatewayText] : captionText ? [] : []) };

  const addNext = direction === 'horizontal' ? { x: port.x + ADD_NEXT_GAP, y: port.y } : { x: NODE_WIDTH, y: NODE_HEIGHT / 2 };

  return (
    <>
      {isDiamond ? (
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
          <circle r={9} className={isHuman ? 'fill-accent' : 'fill-ink-soft'} />
          <NodeTypeIcon typeId={node.nodeType} size={12} x={-6} y={-6} className="text-surface" />
        </g>
      )}
      {isGateway ? (
        // The gateway plus: a bold + inside the diamond, so a parallel fork or join never reads as a decision.
        <path d={`M ${NODE_WIDTH / 2 - 7},21 L ${NODE_WIDTH / 2 + 7},21 M ${NODE_WIDTH / 2},14 L ${NODE_WIDTH / 2},28`} className="stroke-ink" strokeWidth={2.5} strokeLinecap="round" fill="none" aria-hidden="true" pointerEvents="none" data-testid={`gateway-plus-${node.nodeId}`} />
      ) : (
        !isTaskCard &&
        !isDecision && (
          <g aria-hidden="true" pointerEvents="none">
            <NodeTypeIcon typeId={node.nodeType} size={13} x={NODE_WIDTH / 2 - 6.5} y={5} className="text-ink-soft" />
          </g>
        )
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
          {isDiamond ? (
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
          <g transform={`translate(${isDiamond ? NODE_WIDTH * 0.75 + 2 : isTerminal ? NODE_WIDTH / 2 + 26 : NODE_WIDTH - 6}, ${isDiamond ? NODE_HEIGHT * 0.25 - 4 : isTerminal ? NODE_HEIGHT / 2 - 26 : 6})`}>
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
      {/* Words (nodeText.ts): never wider than the box. The full name is the tooltip of every line, and the group's aria-label carries it too. */}
      {textLayout.title.map((l, i) => (
        <text key={i} x={NODE_WIDTH / 2} y={l.y} textAnchor="middle" pointerEvents="none" className={`fill-ink font-sans ${isDiamond || isGateway ? 'text-xs' : 'text-sm'}`} data-testid={`node-title-${node.nodeId}-${i}`}>
          <title>{label}</title>
          {l.text}
        </text>
      ))}
      {rule && decisionText?.rule && (
        <text
          x={NODE_WIDTH / 2}
          y={decisionText.rule.y}
          textAnchor="middle"
          pointerEvents="none"
          className={`font-sans text-xs ${rule.configured ? 'fill-ink-soft' : 'fill-ink-muted italic'}`}
          data-testid={`decision-rule-${node.nodeId}`}
        >
          <title>{rule.full}</title>
          {decisionText.rule.text}
        </text>
      )}
      {isTerminal && captionText && (
        <g pointerEvents="none" data-testid={`terminal-caption-${node.nodeId}`}>
          {captionText.lines.map((l, i) => (
            <text key={i} x={NODE_WIDTH / 2} y={l.y} textAnchor="middle" className="fill-ink font-sans text-xs">
              <title>{label}</title>
              {l.text}
            </text>
          ))}
        </g>
      )}
      {caption && (
        <text x={captionPlacement(NODE_HEIGHT, readOnly || captionBesideLine).x} y={captionPlacement(NODE_HEIGHT, readOnly || captionBesideLine).y} textAnchor={captionPlacement(NODE_HEIGHT, readOnly || captionBesideLine).anchor} pointerEvents="none" className="fill-ink-soft text-xs font-sans font-semibold" data-testid={`node-caption-${node.nodeId}`}>
          {caption}
        </text>
      )}
      {isGateway && joinCaption && (
        <g pointerEvents="none" data-testid={`join-caption-${node.nodeId}`}>
          <text x={NODE_WIDTH / 2} y={NODE_HEIGHT + 14} textAnchor="middle" className="fill-ink-soft text-xs font-sans">
            {joinCaption.waits}
          </text>
          {joinCaption.progress && (
            <text x={NODE_WIDTH / 2} y={NODE_HEIGHT + 28} textAnchor="middle" className="fill-ink text-xs font-sans font-semibold" data-testid={`join-progress-${node.nodeId}`}>
              {joinCaption.progress}
            </text>
          )}
        </g>
      )}
      {cardText?.subtitle && (
        <text x={NODE_WIDTH / 2} y={cardText.subtitle.y} textAnchor="middle" pointerEvents="none" className="fill-ink-soft text-xs font-sans" data-testid={`node-subtitle-${node.nodeId}`}>
          <title>{subLabel}</title>
          {cardText.subtitle.text}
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

      {/* The "add next step" affordance - invisible until the node is hovered/focused, per
          Flowable's own convention of only showing authoring chrome near the element the author is
          actually looking at, not cluttering every node on the canvas at once. */}
      <g
        role="button"
        tabIndex={0}
        aria-label={`Add a step after ${label}`}
        data-testid={`node-add-next-${node.nodeId}`}
        className={`${hovered || focused ? 'opacity-100' : 'opacity-0'} transition-opacity duration-150 focus:opacity-100`}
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
    </>
  );
}
