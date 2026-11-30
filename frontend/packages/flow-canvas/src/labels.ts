// File: labels.ts
// Places the words on lines ("Yes", "No", "On error", "Approved", branch names) so that no word sits on a node, on
// text kept clear around a node (a terminal's caption, a step's status line) or on another word. Each word is a pill
// centred on a straight run of its line. The placer tries a handful of spots along the line's straight runs, in the
// order the host prefers (near the source, or mid-line), rejects any that touch a box, and among the rest picks the one
// that crosses the fewest other lines. When the line has no room at all it still returns the least bad spot, so the
// word is never lost. Pure geometry: no React, no DOM.

import { ARROW_LENGTH, CORNER_RADIUS, LABEL_CHAR_WIDTH, LABEL_PILL_HEIGHT, LABEL_PILL_PADDING, segmentHitsRect, type EdgeRoute } from './routing';
import type { Point, Rect } from './types';

/** One word to place. */
export interface LabelRequest {
  readonly id: string;
  readonly route: EdgeRoute;
  readonly text: string;
  /** Prefer spots near the start of the line (the branch point) instead of the middle. */
  readonly atSource?: boolean;
}

/** Space kept between a pill and a box, in canvas units. */
const LABEL_CLEARANCE = 3;

/** The size of the pill for a word. */
export function pillSize(text: string): { width: number; height: number } {
  return { width: text.length * LABEL_CHAR_WIDTH + 2 * LABEL_PILL_PADDING, height: LABEL_PILL_HEIGHT };
}

/** True when two rectangles overlap once the first is grown by `pad`. */
function overlaps(a: Rect, b: Rect, pad: number): boolean {
  return a.x - pad < b.x + b.width && a.x + a.width + pad > b.x && a.y - pad < b.y + b.height && a.y + a.height + pad > b.y;
}

/**
 * The spots a pill could sit on one line, best first.
 * @param route The routed line.
 * @param text The word.
 * @param atSource Prefer the start of the line.
 * @returns Pill rectangles, each centred on a straight run with room for the pill clear of the corners and the arrowhead.
 * @remarks Steps: for every run long enough, take positions along its usable stretch (the stretch less a corner's radius at each end, and the arrowhead on the last run); order runs by position when `atSource`, else longest first; order positions near the source end, or from the middle outward.
 */
export function labelCandidates(route: EdgeRoute, text: string, atSource: boolean): Rect[] {
  const { width, height } = pillSize(text);
  const pts = route.points;
  const runs: { index: number; length: number }[] = [];
  for (let i = 0; i < pts.length - 1; i += 1) runs.push({ index: i, length: Math.hypot(pts[i + 1].x - pts[i].x, pts[i + 1].y - pts[i].y) });
  const ordered = atSource ? runs : [...runs].sort((a, b) => b.length - a.length);
  const margin = CORNER_RADIUS + 2;
  const fractions = atSource ? [0, 0.2, 0.4, 0.6, 0.8, 1] : [0.5, 0.3, 0.7, 0.1, 0.9];
  const result: Rect[] = [];
  for (const run of ordered) {
    const a = pts[run.index];
    const b = pts[run.index + 1];
    const horizontal = Math.abs(a.y - b.y) < 0.5;
    const along = horizontal ? width : height;
    const last = run.index === pts.length - 2;
    // A run that starts at the source's port or ends at the target's has no corner there; only an inner corner (and the arrowhead) needs room.
    const startMargin = run.index === 0 ? 4 : margin;
    const endMargin = last ? 4 + (route.arrowVisible ? ARROW_LENGTH : 0) : margin;
    const usable = run.length - startMargin - endMargin - along;
    if (usable < 0) continue;
    const dx = (b.x - a.x) / (run.length || 1);
    const dy = (b.y - a.y) / (run.length || 1);
    for (const f of fractions) {
      const distance = startMargin + along / 2 + usable * f;
      const centre: Point = { x: a.x + dx * distance, y: a.y + dy * distance };
      result.push({ x: centre.x - width / 2, y: centre.y - height / 2, width, height });
    }
  }
  return result;
}

/**
 * Places every word.
 * @param requests The words to place, in the order they should claim space.
 * @param obstacles Boxes a pill must not touch (nodes, captions).
 * @param fixed Pills already placed by the host (for example a loop's own words); they count as obstacles too.
 * @param lines Every line of the canvas by id, so a pill can avoid sitting on another line.
 * @returns A rectangle per request id.
 * @remarks
 * Steps:
 * 1. For each request in order, list its candidate spots.
 * 2. Score each: boxes and already-placed pills touched count as collisions; other lines it sits on count as crossings.
 * 3. Take the spot with no collision and the fewest crossings (the first in preference order on a tie); if every spot collides, take the one with the fewest collisions.
 * 4. A line with no candidate at all gets a pill on the middle of its longest run.
 */
export function placeLabels(requests: readonly LabelRequest[], obstacles: readonly Rect[], fixed: readonly Rect[], lines: ReadonlyMap<string, readonly Point[]>): Map<string, Rect> {
  const placed: Rect[] = [...fixed];
  const result = new Map<string, Rect>();
  for (const request of requests) {
    let candidates = labelCandidates(request.route, request.text, request.atSource === true);
    if (candidates.length === 0) {
      const { width, height } = pillSize(request.text);
      const p = request.route.labelPoint;
      candidates = [{ x: p.x - width / 2, y: p.y - height / 2, width, height }];
    }
    let best: Rect | undefined;
    let bestScore = Infinity;
    candidates.forEach((box, order) => {
      let collisions = 0;
      for (const o of obstacles) if (overlaps(box, o, LABEL_CLEARANCE)) collisions += 1;
      for (const o of placed) if (overlaps(box, o, 2)) collisions += 1;
      let crossings = 0;
      for (const [id, pts] of lines) {
        if (id === request.id) continue;
        for (let i = 0; i < pts.length - 1; i += 1) {
          if (segmentHitsRect(pts[i], pts[i + 1], box, 0)) {
            crossings += 1;
            break;
          }
        }
      }
      const score = collisions * 10000 + crossings * 10 + order * 0.01;
      if (score < bestScore) {
        bestScore = score;
        best = box;
      }
    });
    const chosen = best ?? candidates[0];
    placed.push(chosen);
    result.set(request.id, chosen);
  }
  return result;
}
