// File: frames.ts
// The pure half of the canvas frame: the description a host hands the canvas, the bounds each frame
// takes, and the collapse rule (a collapsed frame hides its member nodes and the lines between them,
// and the lines that cross its boundary attach to the one box that stands for it). No React and no
// DOM, so every rule is unit tested directly. The package does not know what a frame MEANS: the host
// says which nodes belong to it and what its header reads; `variant` only picks a colour token set.

import type { ReactNode } from 'react';
import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition, type Rect } from './types';

/** Which token set a frame is drawn with. `loop` is the gold area behind a repeated body; `zone` is reserved for a later rules area. */
export type FlowFrameVariant = 'loop' | 'zone';

/** A thin progress bar and its sentence, shown in the frame header (a run being watched). */
export interface FlowFrameProgress {
  /** Steps done so far. */
  readonly value: number;
  /** Total steps; null when the total is not known yet (the bar then fills to `value` of at least 1 and the aria max is omitted). */
  readonly max: number | null;
  /** The sentence beside the bar, for example "Row 6 of 8, 5 done, 0 failed". */
  readonly text: string;
}

/** What the host draws in the header of a frame. */
export interface FlowFrameHeader {
  readonly title: string;
  /** One line under the title (ellipsised when it does not fit). */
  readonly subtitle?: string;
  /** Small pills after the title, for example "{{item}}". */
  readonly chips?: readonly string[];
}

/** One frame: a rounded tinted area behind a set of nodes. The host builds these; the package never derives them. */
export interface FlowFrameData {
  readonly id: string;
  readonly variant: FlowFrameVariant;
  /** The node that stands for the frame: selected when the header is clicked, and the one box left when the frame is collapsed. It is NOT drawn inside the frame. */
  readonly ownerNodeId: string;
  /** The nodes the frame surrounds. Empty draws a reserved empty area beside the owner. */
  readonly memberNodeIds: readonly string[];
  readonly collapsed: boolean;
  readonly header: FlowFrameHeader;
  /** Extra header content (a `zone` frame shows its rules here). Rendered right of the title block. */
  readonly headerSlot?: ReactNode;
  /** Shown inside an empty frame, for example "Drop steps here". */
  readonly emptyHint?: string;
  readonly progress?: FlowFrameProgress;
  /** Screen-reader name; defaults to the header title. */
  readonly ariaLabel?: string;
}

/** Space between the members and the frame's border. */
export const FRAME_PADDING = 24;
/**
 * Height of the header band: a title row, a subtitle row and a third row reserved for the run progress line. The band is the
 * same with or without progress, so a frame has the same bounds in Studio and on the run page (the run page never moves it,
 * and the progress text and bar always sit on their own row, clear of the title and the subtitle).
 */
export const FRAME_HEADER_HEIGHT = 64;
/** Height of the header band when the frame shows progress (the same as without: the progress row is always reserved). */
export const FRAME_HEADER_HEIGHT_WITH_PROGRESS = FRAME_HEADER_HEIGHT;
/** Height of the header's title and subtitle block (the progress row sits below it). */
export const FRAME_HEADER_TEXT_HEIGHT = 38;
/** Gap between the owner node and an empty frame reserved beside it. */
export const FRAME_EMPTY_GAP = 40;
/** Height of the one-line tag a collapsed frame leaves above its owner. */
export const FRAME_COLLAPSED_TAG_HEIGHT = 22;

/**
 * The header height this frame needs.
 * @param _frame The frame (every frame reserves the same band, so the answer does not depend on it).
 * @returns {@link FRAME_HEADER_HEIGHT}.
 */
export function frameHeaderHeight(_frame: FlowFrameData): number {
  return FRAME_HEADER_HEIGHT;
}

/** The smallest rectangle containing every rectangle given, or null for none. */
function unionRects(rects: readonly Rect[]): Rect | null {
  if (rects.length === 0) return null;
  const x1 = Math.min(...rects.map((r) => r.x));
  const y1 = Math.min(...rects.map((r) => r.y));
  const x2 = Math.max(...rects.map((r) => r.x + r.width));
  const y2 = Math.max(...rects.map((r) => r.y + r.height));
  return { x: x1, y: y1, width: x2 - x1, height: y2 - y1 };
}

/**
 * Computes the rectangle each frame occupies, border included.
 * @param frames The frames to place.
 * @param positions Top-left of every node.
 * @param direction Which way the flow reads (decides where an empty frame sits beside its owner).
 * @returns Bounds by frame id. A frame whose owner and members all have no position is left out.
 * @remarks
 * Steps:
 * 1. Process frames from the smallest member set to the largest, so a frame that holds another is computed after it.
 * 2. A frame with members: the union of its members' node boxes and the bounds of every already computed frame whose members are all among its own (a nested frame), grown by the padding on every side and by the header height on top.
 * 3. A frame with no member positions (an empty body): a reserved box of one node plus padding and header, placed one gap after the owner along the flow.
 * 4. A collapsed frame is the owner's own box (the tag drawn above it lives outside these bounds); nested frames use their own uncollapsed bounds unless the owner was hidden, which the collapse step has already removed.
 * 5. Overlapping or identical member sets are harmless: each frame is computed on its own and nothing here throws.
 */
export function computeFrameBounds(frames: readonly FlowFrameData[], positions: ReadonlyMap<string, NodePosition>, direction: LayoutDirection): Map<string, Rect> {
  const bounds = new Map<string, Rect>();
  const ordered = [...frames].sort((a, b) => a.memberNodeIds.length - b.memberNodeIds.length);
  const memberSets = new Map(frames.map((f) => [f.id, new Set(f.memberNodeIds)]));
  for (const frame of ordered) {
    const owner = positions.get(frame.ownerNodeId);
    if (frame.collapsed) {
      if (owner) bounds.set(frame.id, { x: owner.x, y: owner.y, width: NODE_WIDTH, height: NODE_HEIGHT });
      continue;
    }
    const header = frameHeaderHeight(frame);
    const memberRects: Rect[] = [];
    for (const id of frame.memberNodeIds) {
      const p = positions.get(id);
      if (p) memberRects.push({ x: p.x, y: p.y, width: NODE_WIDTH, height: NODE_HEIGHT });
    }
    const mine = memberSets.get(frame.id) ?? new Set<string>();
    for (const other of ordered) {
      if (other.id === frame.id || other.collapsed) continue;
      const otherBounds = bounds.get(other.id);
      const nested = otherBounds && other.memberNodeIds.length > 0 && other.memberNodeIds.length < frame.memberNodeIds.length && other.memberNodeIds.every((m) => mine.has(m));
      if (nested) memberRects.push(otherBounds);
    }
    const box = unionRects(memberRects);
    if (box) {
      bounds.set(frame.id, { x: box.x - FRAME_PADDING, y: box.y - FRAME_PADDING - header, width: box.width + 2 * FRAME_PADDING, height: box.height + 2 * FRAME_PADDING + header });
      continue;
    }
    if (!owner) continue;
    const width = NODE_WIDTH + 2 * FRAME_PADDING;
    const height = NODE_HEIGHT + 2 * FRAME_PADDING + header;
    bounds.set(
      frame.id,
      direction === 'horizontal'
        ? { x: owner.x + NODE_WIDTH + FRAME_EMPTY_GAP, y: owner.y - FRAME_PADDING - header, width, height }
        : { x: owner.x - FRAME_PADDING, y: owner.y + NODE_HEIGHT + FRAME_EMPTY_GAP, width, height },
    );
  }
  return bounds;
}

/** The minimum a node or edge needs for collapse routing. */
interface HasId {
  readonly id: string;
}
/** The minimum an edge needs for collapse routing. */
interface HasEnds extends HasId {
  readonly from: string;
  readonly to: string;
}

/** The result of {@link collapseFrames}. */
export interface CollapsedView<N extends HasId, E extends HasEnds> {
  readonly nodes: N[];
  readonly edges: E[];
  /** Frames still shown: those whose owner is visible (a frame inside a collapsed frame disappears with it). */
  readonly frames: FlowFrameData[];
  /** Ids of the nodes hidden by a collapsed frame. */
  readonly hiddenNodeIds: ReadonlySet<string>;
}

/**
 * Applies the collapsed state of every frame to the nodes and edges the canvas will draw.
 * @param nodes Every node.
 * @param edges Every edge.
 * @param frames Every frame.
 * @returns The visible nodes, edges and frames, and the hidden node ids.
 * @remarks
 * Steps:
 * 1. Every member of a collapsed frame is hidden and points at the frame's owner. A member that is itself the owner of another collapsed frame resolves further, so nested collapses end at the outermost box.
 * 2. Nodes in the hidden set are dropped.
 * 3. Each edge end that is hidden is replaced by the box that stands for it. An edge whose two ends become the same box is internal and dropped.
 * 4. An edge that was re-attached and now duplicates another visible line (same two ends) is dropped, so the one box does not carry stacked lines.
 * 5. Frames whose owner is hidden are dropped; every other frame, collapsed or not, is kept.
 */
export function collapseFrames<N extends HasId, E extends HasEnds>(nodes: readonly N[], edges: readonly E[], frames: readonly FlowFrameData[]): CollapsedView<N, E> {
  const standsFor = new Map<string, string>();
  for (const frame of frames) {
    if (!frame.collapsed) continue;
    for (const member of frame.memberNodeIds) {
      if (member !== frame.ownerNodeId && !standsFor.has(member)) standsFor.set(member, frame.ownerNodeId);
    }
  }
  /** Follows "stands for" links to the outermost box; a guard stops a pathological cycle. */
  const resolve = (id: string): string => {
    let current = id;
    for (let i = 0; i < 32; i++) {
      const next = standsFor.get(current);
      if (!next || next === current) return current;
      current = next;
    }
    return current;
  };
  const hidden = new Set<string>();
  for (const member of standsFor.keys()) if (resolve(member) !== member) hidden.add(member);

  const visibleEdges: E[] = [];
  const seen = new Set<string>();
  for (const edge of edges) {
    const from = resolve(edge.from);
    const to = resolve(edge.to);
    if (from === to && (from !== edge.from || to !== edge.to)) continue;
    const moved = from !== edge.from || to !== edge.to;
    const key = `${from}>${to}`;
    if (moved && seen.has(key)) continue;
    seen.add(key);
    visibleEdges.push(moved ? { ...edge, from, to } : edge);
  }
  return {
    nodes: nodes.filter((n) => !hidden.has(n.id)),
    edges: visibleEdges,
    frames: frames.filter((f) => !hidden.has(f.ownerNodeId)),
    hiddenNodeIds: hidden,
  };
}
