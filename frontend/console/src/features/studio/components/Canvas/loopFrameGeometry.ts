// File: loopFrameGeometry.ts
// The two placement rules that keep a For Each frame readable (run page loop frame, second fix, 2026-11-29): the line into the loop
// enters BELOW the frame's header band (it never crosses the title, subtitle or progress bar), and the "k of m done" pill under a body
// step sits beside the step's bottom line, not on it. Pure functions with no React, so a unit test checks the geometry directly.
// GraphCanvas uses `entryLaneFor`; NodeShape uses `captionPlacement`.

import { NODE_WIDTH, type LayoutDirection, type Rect } from '@flow-canvas';

/** How far outside the frame's right edge the line into a loop runs in vertical layout (the exit line runs further out, at 28). */
export const ENTRY_LANE_GAP = 14;
/** Gap between a step's caption and the vertical centre line that leaves the step's bottom port. */
export const CAPTION_LINE_GAP = 8;

/**
 * The lane the line into an open For Each body runs along, so it crosses the frame's border below the header band.
 * @param direction Which way the flow reads.
 * @param frame The frame's bounds.
 * @returns Vertical layout: the x of a lane just right of the frame (the line leaves the For Each's right side, runs down the lane and
 *   enters the first body step's right side, below the header band). Horizontal layout: undefined, because the line already runs level
 *   with the body steps and the header band sits above them.
 * @remarks Steps: horizontal returns undefined; vertical returns frame right edge plus ENTRY_LANE_GAP.
 */
export function entryLaneFor(direction: LayoutDirection, frame: Rect): number | undefined {
  return direction === 'vertical' ? frame.x + frame.width + ENTRY_LANE_GAP : undefined;
}

/** Where a step's caption (the "k of m done" pill or "n steps inside") is drawn, in the node's own coordinates. */
export interface CaptionPlacement {
  readonly x: number;
  readonly y: number;
  readonly anchor: 'start' | 'middle' | 'end';
}

/**
 * Places a node's caption just under the node, to the LEFT of the centre line that leaves the bottom port.
 * @param nodeHeight Height of the node box.
 * @param runView True on the run page (read-only canvas); Studio keeps the centred caption it always had.
 * @returns The caption's anchor point: right-aligned at the centre minus CAPTION_LINE_GAP, 14 units under the node.
 * @remarks Steps: outside a run view return the old centred spot; otherwise the line into the next step (vertical flow) or the loop-back line (horizontal flow) leaves the bottom port at the
 *   node's centre x, so a centred caption sat on it; right-aligning the text against a gap short of that x keeps it clear in both layouts.
 */
export function captionPlacement(nodeHeight: number, runView: boolean): CaptionPlacement {
  if (!runView) return { x: NODE_WIDTH / 2, y: nodeHeight + 14, anchor: 'middle' };
  return { x: NODE_WIDTH / 2 - CAPTION_LINE_GAP, y: nodeHeight + 14, anchor: 'end' };
}
