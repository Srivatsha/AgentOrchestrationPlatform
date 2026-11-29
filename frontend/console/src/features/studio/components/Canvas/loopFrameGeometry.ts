// File: loopFrameGeometry.ts
// Placement rules that keep a For Each frame and its three lines readable (run page loop frame, second fix, 2026-11-29; line and label
// fix, 2026-11-29): the line into the loop enters BELOW the frame's header band (it never crosses the title, subtitle or progress bar),
// the line out of the loop runs in its own lane outside the frame (far enough out for its label pill), the loop-back line keeps far
// enough from the frame for its pill, and the caption under a step ("k of m done", "n steps inside") sits beside the step's bottom line,
// not on it. Pure functions with no React, so a unit test checks the geometry directly.
// GraphCanvas uses the route helpers; NodeShape uses `captionPlacement`.

import { FRAME_HEADER_HEIGHT, NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition, type Point, type Rect, type RouteOptions } from '@flow-canvas';

/** How far outside the frame's right edge the line into a loop runs in vertical layout. */
export const ENTRY_LANE_GAP = 14;
/** How far under the For Each the line into the loop runs before it turns toward its lane (vertical layout); the "Each row" pill sits on the drop before it. */
export const ENTRY_JOG = 44;
/** How far above the first body step the line into the loop runs inside the frame, clear of the header band (vertical layout). */
export const ENTRY_STRIP = 12;
/** How far outside the frame the exit line runs: to the right of it in vertical layout (room for the "After all rows" pill, about 110 wide), above it in horizontal layout. */
export const EXIT_LANE_GAP = { vertical: 84, horizontal: 28 } as const;
/** How far the loop-back line runs from the body steps: left of them in vertical layout, below them in horizontal layout (room for the "Next row" pill beside the frame). */
export const LOOP_BACK_CLEARANCE = { vertical: 64, horizontal: 48 } as const;
/** Gap between a step's caption and the vertical centre line that leaves the step's bottom port. */
export const CAPTION_LINE_GAP = 8;

/**
 * The lane the exit line of an open For Each runs along.
 * @param direction Which way the flow reads.
 * @param frame The frame's bounds.
 * @returns Vertical layout: the x of a lane well right of the frame. Horizontal layout: the y of a lane above the frame.
 * @remarks Steps: horizontal returns the frame's top minus the horizontal gap; vertical returns the frame's right edge plus the vertical gap.
 */
export function exitLaneFor(direction: LayoutDirection, frame: Rect): number {
  return direction === 'horizontal' ? frame.y - EXIT_LANE_GAP.horizontal : frame.x + frame.width + EXIT_LANE_GAP.vertical;
}

/**
 * The route of the line from an open For Each into its first body step, so it enters the frame below the header band.
 * @param direction Which way the flow reads.
 * @param owner Top-left of the For Each node.
 * @param body Top-left of the first body step.
 * @param frame The frame's bounds.
 * @returns Vertical layout: corner points (drop out of the For Each's bottom, turn right above the frame, run down a lane just right of the frame, turn left into the frame in the strip under the header band, then down into the step's top), with the label on the first drop. Horizontal layout, or a step that is not below the For Each: undefined, the ordinary route is used (it runs level with the body, under the header band).
 * @remarks Steps: horizontal returns undefined; the turn above the frame sits ENTRY_JOG under the For Each (never past half the gap to the frame); the strip sits ENTRY_STRIP above the step but never inside the header band; give up when the strip would not be below the turn.
 */
export function entryViaFor(direction: LayoutDirection, owner: NodePosition, body: NodePosition, frame: Rect): RouteOptions['via'] | undefined {
  if (direction !== 'vertical') return undefined;
  const centre = owner.x + NODE_WIDTH / 2;
  const bottom = owner.y + NODE_HEIGHT;
  const turn = bottom + Math.min(ENTRY_JOG, Math.max(8, (frame.y - bottom) / 2));
  const lane = frame.x + frame.width + ENTRY_LANE_GAP;
  const strip = Math.min(Math.max(body.y - ENTRY_STRIP, frame.y + FRAME_HEADER_HEIGHT + 4), body.y - 4);
  if (strip <= turn + 8) return undefined;
  const points: Point[] = [
    { x: centre, y: turn },
    { x: lane, y: turn },
    { x: lane, y: strip },
    { x: body.x + NODE_WIDTH / 2, y: strip },
  ];
  return { points, fromSide: 'bottom', toSide: 'top', labelSegment: 0 };
}

/**
 * How far the loop-back line of a For Each runs from the body steps.
 * @param direction Which way the flow reads.
 * @returns The clearance for that layout.
 */
export function loopBackClearanceFor(direction: LayoutDirection): number {
  return LOOP_BACK_CLEARANCE[direction];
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
 * @param besideLine True on the run page (read-only canvas) and under a collapsed For Each, where a line leaves the bottom port; Studio keeps the centred caption it always had.
 * @returns The caption's anchor point: right-aligned at the centre minus CAPTION_LINE_GAP, 14 units under the node.
 * @remarks Steps: when no line leaves the bottom port return the old centred spot; otherwise the line into the next step (vertical flow), the loop-back line (horizontal flow) or the collapsed For Each's exit line (either flow) leaves the bottom port at the
 *   node's centre x, so a centred caption sat on it; right-aligning the text against a gap short of that x keeps it clear in both layouts.
 */
export function captionPlacement(nodeHeight: number, besideLine: boolean): CaptionPlacement {
  if (!besideLine) return { x: NODE_WIDTH / 2, y: nodeHeight + 14, anchor: 'middle' };
  return { x: NODE_WIDTH / 2 - CAPTION_LINE_GAP, y: nodeHeight + 14, anchor: 'end' };
}
