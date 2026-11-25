// File: edgeStyle.ts
// How a Studio edge looks and reads on the canvas: the Studio half of the seam with the flow-canvas
// package. The package routes and draws the line; this file decides its colour (design-token variables),
// its label text (today the condition name, with "(retry loop)" on the loop-closing edge, atlas §02's
// wording) and its screen-reader name. Pass B of build-canvas-connectors replaces the wording with plain
// words (Yes, No, On error, Approved) and sets source ports for decision corners, through this one function.
//
// Run view keeps today's meaning: a taken edge is accent and thick, an untaken one muted, thin and dashed
// (thickness and dash come from the package's run state, so the meaning never relies on colour alone).

import type { FlowEdgeData, FlowEdgeStyle } from '@flow-canvas';
import type { GraphEdge } from '../../domain/types';

/** What the style needs to know about one edge beyond what the canvas knows. */
export interface StudioEdgeFacts {
  readonly edge: GraphEdge;
  /** Both ends belong to the same detected cycle. */
  readonly isCycleMember: boolean;
  /** The edge points back against the flow and closes the loop. */
  readonly isLoopClose: boolean;
  readonly isSelected: boolean;
}

/**
 * Builds the canvas style for one Studio edge.
 *
 * Steps:
 * 1. Colour: run view first (taken accent, untaken muted), then cycle members and the selected edge in accent, else soft ink. All are design-token variables.
 * 2. Label: the loop-closing edge always reads "<condition> (retry loop)"; any other edge shows its condition unless it is Always.
 * 3. Screen-reader name: the edge id and condition, plus "loop-back retry edge" on the loop-closing edge.
 */
export function studioEdgeStyle(facts: StudioEdgeFacts, runState: FlowEdgeData['runState']): FlowEdgeStyle {
  const { edge, isCycleMember, isLoopClose, isSelected } = facts;
  const color =
    runState === 'taken' ? 'var(--color-accent)' : runState === 'untaken' ? 'var(--color-ink-muted)' : isCycleMember || isSelected ? 'var(--color-accent)' : 'var(--color-ink-soft)';
  const labelColor = runState === 'untaken' ? 'var(--color-ink-muted)' : isCycleMember || runState === 'taken' ? 'var(--color-accent)' : 'var(--color-ink-soft)';
  const label = isLoopClose ? `${edge.conditionType} (retry loop)` : edge.conditionType === 'Always' ? undefined : edge.conditionType;
  return {
    color,
    labelColor,
    label,
    ariaLabel: `Edge ${edge.edgeId}, condition ${edge.conditionType}${isLoopClose ? ', loop-back retry edge' : ''}`,
  };
}
