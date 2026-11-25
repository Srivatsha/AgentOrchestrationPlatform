// File: types.ts
// The small vocabulary every part of the flow-canvas package shares: points, rectangles, the node box,
// the flow direction, the shapes a node can have and the four sides a line can leave or enter by.
// Nothing here knows what a node MEANS; the host application owns that.

/** A plain 2D point in canvas units (the SVG user space; one unit is one pixel at 100% zoom). */
export interface Point {
  readonly x: number;
  readonly y: number;
}

/** One node's top-left corner in canvas units. */
export type NodePosition = Point;

/** An axis-aligned rectangle in canvas units. */
export interface Rect {
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

/** A width and a height (viewport or content size). */
export interface Size {
  readonly width: number;
  readonly height: number;
}

/** Every node occupies this box, whatever shape is drawn inside it. */
export const NODE_WIDTH = 200;
/** See {@link NODE_WIDTH}. */
export const NODE_HEIGHT = 64;

/** Which way the main flow reads: left to right, or top to bottom. */
export type LayoutDirection = 'horizontal' | 'vertical';

/** The outline a node is drawn with. The package only needs the outline, to meet it with a line. */
export type ShapeKind = 'circle' | 'diamond' | 'rect';

/** The side of a node a line leaves from or arrives at. */
export type PortSide = 'left' | 'right' | 'top' | 'bottom';
