// File: edgeStyle.ts
// How a Studio edge looks and reads on the canvas: the Studio half of the seam with the flow-canvas
// package. The package routes and draws the line; this file decides its colour (design-token variables),
// its plain-word label, its dash, which side of the source it leaves by (a decision's corners), whether it
// fans out or in, and its screen-reader name.
//
// Words (owner, 2026-11-25; display only, the saved graph keeps Always / OnSuccess / OnFailure):
//   decision OnSuccess = "Yes" (green), decision OnFailure = "No" (orange); approval OnSuccess = "Approved" (gold);
//   any other OnFailure = "On error" (red, dashed); OnSuccess and Always on other nodes are unlabelled;
//   the loop-closing edge = "retry loop" in its own colour. A decision or approval branch that also closes a
//   loop keeps its word in front ("No · retry loop") so the branch is never lost. The label always shows,
//   so colour never carries the meaning alone, and the screen-reader name uses the same words.
//
// For Each (build-studio-loop-frame, 2026-11-28): the three lines of a For Each take the loop's own words and gold
// (the frame colour): the line into the body "each row", the line back from the last body step a dashed "next row" (it
// replaces "retry loop", which stays for every other loop), the line leaving the loop "after all rows"; "item" instead
// of "row" when the step before is not a Read table. The branch word still leads ("No · next row").
//
// Updated 2026-11-29 (run page loop frame fix): the "next row" word sits on the outer side of its line (below it in horizontal
// layout, left of it in vertical) and the "after all rows" word sits mid-line, so neither lands on the frame; GraphCanvas routes the
// exit line around the frame (bypass lane).
//
// Updated 2026-11-29 (loop line and label fix): the words are "Each row" / "Next row" / "After all rows" ("item" for non-table loops), each on
// a pill centred on a straight run (nothing clips or strikes through it). The line into the body and the loop-back are frame gold; the exit line
// keeps the normal edge colour so the two lines leaving the For Each never look alike.
//
// Router (17.1a, build-router-step): each line of a Router carries the name its author gave it, drawn like the other branch words on a pill-free label; the fallback
// line reads "<name> (fallback)" and is dashed, so the line taken when the agent cannot decide is never mistaken for a choice (the words carry the meaning, not the dash alone).
//
// Run view keeps today's meaning: a taken edge is accent and thick, an untaken one muted, thin and dashed
// (thickness and dash come from the package's run state, so the meaning never relies on colour alone).

import type { FlowEdgeData, FlowEdgeStyle, PortSide } from '@flow-canvas';
import { APPROVAL_HUMAN_TYPE_ID } from '../../domain/nodeTypes/approvalHumanNodeType';
import { DECISION_TYPE_ID } from '../../domain/nodeTypes/decisionNodeType';
import { PARALLEL_FORK_TYPE_ID } from '../../domain/nodeTypes/parallelForkNodeType';
import { PARALLEL_JOIN_TYPE_ID } from '../../domain/nodeTypes/parallelJoinNodeType';
import type { GraphEdge } from '../../domain/types';
import { fanOf } from './gatewayInfo';

/** The meaning a branch word carries; each has its own design-token colour. */
export type EdgeTone = 'yes' | 'no' | 'approved' | 'error';

/** The plain word, and the tone it is drawn in, for one edge (before the loop wording is added). */
export interface EdgeWords {
  readonly label?: string;
  readonly tone?: EdgeTone;
}

/** Colour of each tone, as design-token variables (tokens.css). */
export const TONE_COLOR: Readonly<Record<EdgeTone, string>> = {
  yes: 'var(--color-success)',
  no: 'var(--color-flow-no)',
  approved: 'var(--color-human)',
  error: 'var(--color-danger)',
};

/** Colour of a line the run actually took: success green, never the brand red, which reads as failure (owner, 2026-11-25). */
export const TAKEN_COLOR = 'var(--color-success)';

/** Colour of the loop-closing edge and its "retry loop" label. */
export const LOOP_COLOR = 'var(--color-flow-loop)';

/** Colour of the three For Each lines and their words (the frame's ink token). */
export const FOR_EACH_LINE_COLOR = 'var(--color-flow-frame-loop-ink)';

/** The part a line plays for a For Each: into the body, back from the last body step, or out of the loop. */
export type LoopRole = 'body-entry' | 'loop-back' | 'exit';

/** The words of one For Each (from loopWording.ts), as far as an edge needs them. */
export interface LoopEdgeWords {
  readonly each: string;
  readonly next: string;
  readonly after: string;
}

/** What the style needs to know about one edge beyond what the canvas knows. */
export interface StudioEdgeFacts {
  readonly edge: GraphEdge;
  /** Both ends belong to the same detected cycle. */
  readonly isCycleMember: boolean;
  /** The edge points back against the flow and closes the loop. */
  readonly isLoopClose: boolean;
  readonly isSelected: boolean;
  /** Node type id of the edge's source node (decides Yes / No / Approved / On error and the corner it leaves by). */
  readonly sourceTypeId?: string;
  /** Node type id of the edge's target node (an edge into a join is a fan-in). */
  readonly targetTypeId?: string;
  /** Which way the main flow reads; default horizontal. */
  readonly direction?: 'horizontal' | 'vertical';
  /** Target minus source position across the flow (x in vertical layout, y in horizontal); negative means the target sits left of (or above) the source. */
  readonly crossOffset?: number;
  /** For a decision's No line: whether the same decision's Yes target is in line (decides who takes the flow corner). */
  readonly yesInLine?: boolean;
  /** Set when the edge is a line of a Router (derived from the Router's Lines property, never stored on the edge): its name and whether it is the fallback. */
  readonly routerLine?: { readonly name: string; readonly fallback: boolean };
  /** Set when the edge is one of a For Each's three lines (derived from the graph, never stored). */
  readonly loopRole?: LoopRole;
  /** The words to use with `loopRole`. */
  readonly loopWords?: LoopEdgeWords;
  /** Another forward line into the same target has the same condition: they merge into one trunk above the target (see `sharedInputEdgeIds`). */
  readonly sharedInput?: boolean;
}

/**
 * The edges that share a target and a condition with at least one other edge, so they can merge into one trunk above the target.
 * @param edges Every edge with its id, target, condition and whether it closes a loop.
 * @returns The ids of the edges that merge.
 * @remarks Steps: skip loop-closing edges; group the rest by target and condition; every edge of a group of two or more merges.
 */
export function sharedInputEdgeIds(edges: readonly { readonly id: string; readonly to: string; readonly conditionType: string; readonly loopClose: boolean }[]): Set<string> {
  const groups = new Map<string, string[]>();
  for (const e of edges) {
    if (e.loopClose) continue;
    const key = `${e.to}|${e.conditionType}`;
    groups.set(key, [...(groups.get(key) ?? []), e.id]);
  }
  return new Set([...groups.values()].filter((g) => g.length > 1).flat());
}

/**
 * The plain word for a condition on a given kind of source node.
 *
 * Steps:
 * 1. A decision: OnSuccess is "Yes", OnFailure is "No".
 * 2. A human approval: OnSuccess is "Approved" (a rejection ends the run Cancelled, so there is no line for it).
 * 3. Any node's OnFailure that is not a decision's No is "On error".
 * 4. Everything else (Always, or OnSuccess on an ordinary node) has no word.
 */
export function edgeWords(conditionType: GraphEdge['conditionType'], sourceTypeId: string | undefined): EdgeWords {
  if (sourceTypeId === DECISION_TYPE_ID) {
    if (conditionType === 'OnSuccess') return { label: 'Yes', tone: 'yes' };
    if (conditionType === 'OnFailure') return { label: 'No', tone: 'no' };
    return {};
  }
  if (sourceTypeId === APPROVAL_HUMAN_TYPE_ID && conditionType === 'OnSuccess') return { label: 'Approved', tone: 'approved' };
  if (conditionType === 'OnFailure') return { label: 'On error', tone: 'error' };
  return {};
}

/** Canvas units across the flow within which a target counts as "in line" with its decision. */
export const ALIGN_TOLERANCE = 60;

/**
 * The side of the source node an edge leaves by, or undefined to let the canvas choose.
 *
 * Steps:
 * 1. Each decision line leaves by the corner facing its target (owner, 2026-11-25), so Yes and No do not cross:
 *    a target in line with the decision (within ALIGN_TOLERANCE across the flow) is reached from the flow corner (right, or bottom
 *    in vertical layout); a target off to one side is reached from that side's corner (top or bottom, or left or right).
 * 2. Yes takes the flow corner when its target is in line. No takes it only when its own target is in line and the Yes target is not
 *    (`yesInLine` false); otherwise an in-line No uses the default side corner (bottom, or right), as before.
 * 3. A parallel fork sends its branches out of the flow corner and its OnFailure line out of the side corner facing its target.
 * 4. Every other node, and a decision's Always edge, keeps the canvas's own choice.
 */
export function sourcePortFor(
  conditionType: GraphEdge['conditionType'],
  sourceTypeId: string | undefined,
  direction: 'horizontal' | 'vertical',
  crossOffset = 0,
  yesInLine = true,
): PortSide | undefined {
  const flow: PortSide = direction === 'horizontal' ? 'right' : 'bottom';
  const inLine = Math.abs(crossOffset) < ALIGN_TOLERANCE;
  const negativeSide: PortSide = direction === 'horizontal' ? 'top' : 'left';
  const positiveSide: PortSide = direction === 'horizontal' ? 'bottom' : 'right';
  const cross: PortSide = crossOffset < -8 ? negativeSide : positiveSide;
  if (sourceTypeId === DECISION_TYPE_ID) {
    if (conditionType === 'OnSuccess') return inLine ? flow : cross;
    if (conditionType === 'OnFailure') return inLine && !yesInLine ? flow : cross;
    return undefined;
  }
  if (sourceTypeId === PARALLEL_FORK_TYPE_ID) return conditionType === 'OnFailure' ? cross : flow;
  return undefined;
}

/**
 * Builds the canvas style for one Studio edge.
 *
 * Steps:
 * 1. Words: `edgeWords` gives the plain label and its tone; a loop-closing edge reads "retry loop" (with the branch word in front when it has one).
 * 2. Colour: run view first (taken accent, untaken muted), then the selected edge in accent, then the loop colour, the tone colour, a cycle member's accent, else soft ink. All are design-token variables.
 * 3. Shape: "On error" is dashed; a decision's corner and a fork's corners come from `sourcePortFor`; an edge into a join, and a fork or for-each branch, ride a shared trunk (`fanOf`); an edge into a join enters its flow-side corner.
 * 3b. A Router line's label is its own name ("<name> (fallback)" and dashed for the fallback line); an OnFailure edge of a Router stays "On error".
 * 4. Label sits near the source (the branch point), except on the loop line where it sits mid-line. Screen-reader name: the edge id, the same words, the condition, and "loop-back retry edge" on the loop line.
 */
export function studioEdgeStyle(facts: StudioEdgeFacts, runState: FlowEdgeData['runState']): FlowEdgeStyle {
  const { edge, isCycleMember, isLoopClose, isSelected, sourceTypeId, targetTypeId, direction = 'horizontal' } = facts;
  const { label: edgeWord, tone } = edgeWords(edge.conditionType, sourceTypeId);
  // A Router line is named by its author; a fallback line also says so in words.
  const routerWord = facts.routerLine && edge.conditionType !== 'OnFailure' ? (facts.routerLine.fallback ? `${facts.routerLine.name} (fallback)` : facts.routerLine.name) : undefined;
  const word = routerWord ?? edgeWord;
  const toneColor = tone ? TONE_COLOR[tone] : undefined;
  const forEachWord = facts.loopRole && facts.loopWords ? (facts.loopRole === 'body-entry' ? facts.loopWords.each : facts.loopRole === 'loop-back' ? facts.loopWords.next : facts.loopWords.after) : undefined;
  const label = forEachWord ? (word && facts.loopRole === 'loop-back' ? `${word} · ${forEachWord}` : forEachWord) : isLoopClose ? (word ? `${word} · retry loop` : 'retry loop') : word;
  // The line into the body and the loop-back are the frame's gold; the exit line keeps the normal edge colour, so the two lines that leave the For Each never look alike.
  const forEachColor = forEachWord && facts.loopRole !== 'exit' ? FOR_EACH_LINE_COLOR : undefined;

  const color =
    runState === 'taken'
      ? TAKEN_COLOR
      : runState === 'untaken'
        ? 'var(--color-ink-muted)'
        : isSelected
          ? 'var(--color-accent)'
          : forEachColor
            ? forEachColor
            : isLoopClose
              ? LOOP_COLOR
              : (toneColor ?? (isCycleMember ? 'var(--color-accent)' : 'var(--color-ink-soft)'));
  const labelColor = runState === 'untaken' ? 'var(--color-ink-muted)' : runState === 'taken' ? TAKEN_COLOR : forEachColor ? forEachColor : isLoopClose ? LOOP_COLOR : (toneColor ?? (isCycleMember ? 'var(--color-accent)' : 'var(--color-ink-soft)'));

  const fan = fanOf(sourceTypeId, targetTypeId, edge.conditionType);
  const intoJoin = targetTypeId === PARALLEL_JOIN_TYPE_ID && !isLoopClose;
  return {
    color,
    labelColor,
    label,
    // A For Each line's word sits on a pill centred on a straight run chosen by the geometry (loopFrameGeometry.ts), so the line never strikes through it
    // and no node or frame edge covers it. Under a collapsed For Each the one visible line is the exit; it keeps its pill mid-line (the line runs on to the
    // next step past the hidden body), and the "n steps inside" caption sits to the left of it.
    labelPosition: isLoopClose || facts.loopRole ? 'middle' : 'source',
    labelPill: forEachWord ? true : undefined,
    // Every other word (Yes, No, Approved, On error, retry loop) is placed by the canvas on a spot clear of nodes, captions and other words (labels.ts).
    labelAuto: forEachWord ? undefined : true,
    // Several "On error" lines into one target share a lane and enter it once (bundles.ts).
    bundleKey: tone === 'error' && !isLoopClose && !facts.loopRole ? 'on-error' : undefined,
    dashed: tone === 'error' || facts.loopRole === 'loop-back' || (routerWord !== undefined && facts.routerLine?.fallback === true),
    sourcePort: isLoopClose ? undefined : sourcePortFor(edge.conditionType, sourceTypeId, direction, facts.crossOffset, facts.yesInLine),
    targetPort: intoJoin ? (direction === 'horizontal' ? 'left' : 'top') : undefined,
    // Lines that share a target and a condition (two approvals into one end) merge into one trunk just above it, with one arrowhead (2026-11-29).
    trunk: isLoopClose ? undefined : (fan ?? (facts.sharedInput ? 'in' : undefined)),
    ariaLabel: `Edge ${edge.edgeId}${label ? `, ${label}` : ''}, condition ${edge.conditionType}${facts.loopRole === 'loop-back' ? ', loop-back to the For Each, next repetition' : isLoopClose ? ', loop-back retry edge' : ''}`,
  };
}
