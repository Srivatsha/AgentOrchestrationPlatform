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

/** Colour of the loop-closing edge and its "retry loop" label. */
export const LOOP_COLOR = 'var(--color-flow-loop)';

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

/**
 * The side of the source node an edge leaves by, or undefined to let the canvas choose.
 *
 * Steps:
 * 1. A decision sends Yes out of the corner facing the flow (right, or bottom in vertical layout) and No out of a side corner.
 * 2. The side corner faces the target (owner, 2026-11-25): bottom or right by default, top or left when the target sits above or left
 *    of the source by more than a few pixels, so the No line does not cross the Yes line.
 * 3. A parallel fork sends its branches out of the flow corner and its OnFailure line out of the side corner chosen the same way.
 * 4. Every other node, and a decision's Always edge, keeps the canvas's own choice.
 */
export function sourcePortFor(conditionType: GraphEdge['conditionType'], sourceTypeId: string | undefined, direction: 'horizontal' | 'vertical', crossOffset = 0): PortSide | undefined {
  const flow: PortSide = direction === 'horizontal' ? 'right' : 'bottom';
  const towardTarget = crossOffset < -8;
  const cross: PortSide = direction === 'horizontal' ? (towardTarget ? 'top' : 'bottom') : towardTarget ? 'left' : 'right';
  if (sourceTypeId === DECISION_TYPE_ID) return conditionType === 'OnSuccess' ? flow : conditionType === 'OnFailure' ? cross : undefined;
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
 * 4. Label sits near the source (the branch point), except on the loop line where it sits mid-line. Screen-reader name: the edge id, the same words, the condition, and "loop-back retry edge" on the loop line.
 */
export function studioEdgeStyle(facts: StudioEdgeFacts, runState: FlowEdgeData['runState']): FlowEdgeStyle {
  const { edge, isCycleMember, isLoopClose, isSelected, sourceTypeId, targetTypeId, direction = 'horizontal' } = facts;
  const { label: word, tone } = edgeWords(edge.conditionType, sourceTypeId);
  const toneColor = tone ? TONE_COLOR[tone] : undefined;
  const label = isLoopClose ? (word ? `${word} · retry loop` : 'retry loop') : word;

  const color =
    runState === 'taken'
      ? 'var(--color-accent)'
      : runState === 'untaken'
        ? 'var(--color-ink-muted)'
        : isSelected
          ? 'var(--color-accent)'
          : isLoopClose
            ? LOOP_COLOR
            : (toneColor ?? (isCycleMember ? 'var(--color-accent)' : 'var(--color-ink-soft)'));
  const labelColor = runState === 'untaken' ? 'var(--color-ink-muted)' : runState === 'taken' ? 'var(--color-accent)' : isLoopClose ? LOOP_COLOR : (toneColor ?? (isCycleMember ? 'var(--color-accent)' : 'var(--color-ink-soft)'));

  const fan = fanOf(sourceTypeId, targetTypeId, edge.conditionType);
  const intoJoin = targetTypeId === PARALLEL_JOIN_TYPE_ID && !isLoopClose;
  return {
    color,
    labelColor,
    label,
    labelPosition: isLoopClose ? 'middle' : 'source',
    dashed: tone === 'error',
    sourcePort: isLoopClose ? undefined : sourcePortFor(edge.conditionType, sourceTypeId, direction, facts.crossOffset),
    targetPort: intoJoin ? (direction === 'horizontal' ? 'left' : 'top') : undefined,
    trunk: isLoopClose ? undefined : fan,
    ariaLabel: `Edge ${edge.edgeId}${label ? `, ${label}` : ''}, condition ${edge.conditionType}${isLoopClose ? ', loop-back retry edge' : ''}`,
  };
}
