// File: svgCoordinates.ts
// The one DOM helper every pointer gesture on the canvas (node drag, marquee, drag-to-connect,
// edge reconnect) shares: converting a pointer event's CLIENT coordinates into the SVG's own user
// space. Extracted from NodeShape.tsx so those gestures cannot drift into slightly different
// conversions.

import type { NodePosition } from './layout';

/**
 * Converts client-space coordinates into this SVG's user-space coordinates via its current screen
 * transform - correct at any zoom level with no special-casing. Returns null where there is no real
 * layout engine (jsdom does not implement getScreenCTM) rather than throwing, so gestures simply
 * never engage there; they are verified live in a browser.
 */
export function clientToSvgPoint(svg: SVGSVGElement, clientX: number, clientY: number): NodePosition | null {
  const screenCtm = svg.getScreenCTM();
  if (!screenCtm) {
    return null;
  }
  const point = new DOMPoint(clientX, clientY).matrixTransform(screenCtm.inverse());
  return { x: point.x, y: point.y };
}

/** Finds the graph node id under a client-space point (drop-target detection for drag-to-connect), or null over empty canvas. */
export function nodeIdAtClientPoint(clientX: number, clientY: number): string | null {
  const element = document.elementFromPoint(clientX, clientY);
  const nodeElement = element?.closest('[data-node-id]');
  return nodeElement?.getAttribute('data-node-id') ?? null;
}
