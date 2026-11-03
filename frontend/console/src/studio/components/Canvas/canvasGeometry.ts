// File: canvasGeometry.ts
// Pure canvas math shared by GraphCanvas (marquee, group drag), the minimap, fit-to-screen, node
// search "reveal", and the keyboard nudge. Kept free of React/DOM on purpose so every rule here is
// unit-testable (canvasGeometry.test.ts) - the live gestures that call into it can then only get
// the wiring wrong, not the arithmetic.
//
// Coordinates: "content" space is the SVG user space layout.ts positions live in (unscaled);
// "scroll" space is CSS pixels inside the scrolling viewport, i.e. content * zoom.

import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './layout';

/** An axis-aligned rectangle in content space. */
export interface Rect {
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

/** The visible size of the scrolling viewport, in CSS pixels. */
export interface ViewportSize {
  readonly width: number;
  readonly height: number;
}

/** Keyboard nudge distance in content units (Shift = coarse). */
export const NUDGE_STEP = 10;
export const NUDGE_STEP_COARSE = 50;

/** Right/bottom margin added beyond the furthest node so the "+" affordance and popover are never clipped. */
const CONTENT_MARGIN_X = 260;
const CONTENT_MARGIN_Y = 140;

/** The bounding box a node occupies (the full NODE_WIDTH x NODE_HEIGHT box, whatever its drawn shape). */
export function nodeRect(position: NodePosition): Rect {
  return { x: position.x, y: position.y, width: NODE_WIDTH, height: NODE_HEIGHT };
}

/** Builds the normalized rectangle spanned by two corner points, whichever order/direction they were dragged in. */
export function rectFromPoints(a: NodePosition, b: NodePosition): Rect {
  return { x: Math.min(a.x, b.x), y: Math.min(a.y, b.y), width: Math.abs(a.x - b.x), height: Math.abs(a.y - b.y) };
}

/** True when two rectangles overlap by any amount (touching edges do not count). */
export function rectsIntersect(a: Rect, b: Rect): boolean {
  return a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
}

/**
 * Marquee hit-testing: ids of every node whose bounding box overlaps the marquee. "Touch" selection
 * (any overlap) rather than "enclose" selection, because the diamond/circle shapes do not fill their
 * boxes and requiring full enclosure makes large graphs tedious to box-select.
 */
export function nodesInRect(positions: ReadonlyMap<string, NodePosition>, marquee: Rect): string[] {
  const hits: string[] = [];
  for (const [nodeId, position] of positions) {
    if (rectsIntersect(nodeRect(position), marquee)) {
      hits.push(nodeId);
    }
  }
  return hits;
}

/**
 * Moves a set of nodes by (dx, dy), clamping the SHARED delta so no moved node crosses x<0 or y<0.
 * The SVG viewBox starts at the origin and the scroller cannot scroll into negative space, so a node
 * dragged past it would vanish. Clamping the delta (not each node) preserves the group's relative
 * arrangement when it hits the edge. Nodes not in `ids` or not in `positions` are ignored.
 */
export function translatePositions(
  positions: ReadonlyMap<string, NodePosition>,
  ids: Iterable<string>,
  dx: number,
  dy: number,
): Map<string, NodePosition> {
  const moving: Array<[string, NodePosition]> = [];
  for (const id of ids) {
    const p = positions.get(id);
    if (p) moving.push([id, p]);
  }
  const minX = Math.min(...moving.map(([, p]) => p.x));
  const minY = Math.min(...moving.map(([, p]) => p.y));
  const clampedDx = moving.length > 0 ? Math.max(dx, -minX) : dx;
  const clampedDy = moving.length > 0 ? Math.max(dy, -minY) : dy;
  return new Map(moving.map(([id, p]) => [id, { x: p.x + clampedDx, y: p.y + clampedDy }]));
}

/** Arrow-key nudge: 10 units, or 50 with Shift. Returns the new positions of the nudged nodes only. */
export function nudgePositions(
  positions: ReadonlyMap<string, NodePosition>,
  ids: Iterable<string>,
  direction: 'left' | 'right' | 'up' | 'down',
  coarse: boolean,
): Map<string, NodePosition> {
  const step = coarse ? NUDGE_STEP_COARSE : NUDGE_STEP;
  const dx = direction === 'left' ? -step : direction === 'right' ? step : 0;
  const dy = direction === 'up' ? -step : direction === 'down' ? step : 0;
  return translatePositions(positions, ids, dx, dy);
}

/** The unscaled SVG content size for a set of positions (same rule GraphCanvas sized its viewBox with before this module existed). */
export function computeContentSize(positions: ReadonlyMap<string, NodePosition>): ViewportSize {
  const all = Array.from(positions.values());
  return {
    width: Math.max(400, ...all.map((p) => p.x + CONTENT_MARGIN_X)),
    height: Math.max(300, ...all.map((p) => p.y + CONTENT_MARGIN_Y)),
  };
}

/** The tight bounding box around every node, or null for an empty graph. */
export function computeNodeBounds(positions: ReadonlyMap<string, NodePosition>): Rect | null {
  const all = Array.from(positions.values());
  if (all.length === 0) return null;
  const minX = Math.min(...all.map((p) => p.x));
  const minY = Math.min(...all.map((p) => p.y));
  const maxX = Math.max(...all.map((p) => p.x + NODE_WIDTH));
  const maxY = Math.max(...all.map((p) => p.y + NODE_HEIGHT));
  return { x: minX, y: minY, width: maxX - minX, height: maxY - minY };
}

/** Result of {@link computeFit}: the zoom to apply and the scroll offsets (CSS px) that place the graph's top-left at `padding`. */
export interface FitResult {
  readonly zoom: number;
  readonly scrollLeft: number;
  readonly scrollTop: number;
}

/**
 * Fit-to-screen: the largest zoom (clamped to [minZoom, maxZoom], rounded down to a 1% step so the
 * zoom label stays a clean number) at which the whole node bounding box fits inside the viewport
 * with `padding` CSS px on each side, plus the scroll offsets that bring it into view. Centers the
 * graph along whichever axis has spare room. Returns null for an empty graph or an unmeasured
 * (zero-size) viewport so the caller can leave the view alone.
 */
export function computeFit(
  bounds: Rect | null,
  viewport: ViewportSize,
  options: { padding: number; minZoom: number; maxZoom: number },
): FitResult | null {
  if (!bounds || viewport.width <= 0 || viewport.height <= 0) return null;
  const availW = Math.max(1, viewport.width - 2 * options.padding);
  const availH = Math.max(1, viewport.height - 2 * options.padding);
  const raw = Math.min(availW / bounds.width, availH / bounds.height);
  const zoom = Math.min(options.maxZoom, Math.max(options.minZoom, Math.floor(raw * 100) / 100));
  const spareX = Math.max(0, viewport.width - bounds.width * zoom) / 2;
  const spareY = Math.max(0, viewport.height - bounds.height * zoom) / 2;
  return {
    zoom,
    scrollLeft: Math.max(0, bounds.x * zoom - spareX),
    scrollTop: Math.max(0, bounds.y * zoom - spareY),
  };
}

/** Scroll offsets (CSS px, never negative) that center a node in the viewport at the given zoom - used by node search "reveal". */
export function computeCenterScroll(position: NodePosition, zoom: number, viewport: ViewportSize): { left: number; top: number } {
  const cx = (position.x + NODE_WIDTH / 2) * zoom;
  const cy = (position.y + NODE_HEIGHT / 2) * zoom;
  return { left: Math.max(0, cx - viewport.width / 2), top: Math.max(0, cy - viewport.height / 2) };
}

/** Uniform content-to-minimap mapping: `scale` plus the letterbox offsets that center the content in the minimap box. */
export interface MinimapTransform {
  readonly scale: number;
  readonly offsetX: number;
  readonly offsetY: number;
}

/** Computes how content of `content` size is scaled and centered inside a `map`-sized minimap box. */
export function computeMinimapTransform(content: ViewportSize, map: ViewportSize): MinimapTransform {
  const scale = Math.min(map.width / content.width, map.height / content.height);
  return { scale, offsetX: (map.width - content.width * scale) / 2, offsetY: (map.height - content.height * scale) / 2 };
}

/** Converts a point inside the minimap box (CSS px from its top-left) to content space - the inverse of the minimap's draw transform, used for click/drag panning. */
export function minimapPointToContent(point: NodePosition, transform: MinimapTransform): NodePosition {
  return { x: (point.x - transform.offsetX) / transform.scale, y: (point.y - transform.offsetY) / transform.scale };
}
