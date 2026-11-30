// File: index.ts
// The ONLY public entry of the flow-canvas package. Everything a host application may use is
// exported from here; the other files in this folder are internal. The package depends on React
// (a peer dependency) and nothing else, and never imports from a host application.

export { FlowCanvas } from './FlowCanvas';
export type { FlowCanvasNode, FlowCanvasProps, FlowGesture } from './FlowCanvas';
export { FlowEdge } from './FlowEdge';
export type { FlowEdgeData, FlowEdgeProps, FlowEdgeStyle } from './FlowEdge';
export { FlowFrame } from './FlowFrame';
export type { FlowFrameProps } from './FlowFrame';
export {
  FRAME_COLLAPSED_TAG_HEIGHT,
  FRAME_EMPTY_GAP,
  FRAME_HEADER_HEIGHT,
  FRAME_HEADER_HEIGHT_WITH_PROGRESS,
  FRAME_HEADER_TEXT_HEIGHT,
  FRAME_PADDING,
  collapseFrames,
  computeFrameBounds,
  frameHeaderHeight,
} from './frames';
export type { CollapsedView, FlowFrameData, FlowFrameHeader, FlowFrameProgress, FlowFrameVariant } from './frames';
export { FlowNodeFrame } from './FlowNodeFrame';
export type { FlowNodeFrameProps, FlowNodeRenderContext } from './FlowNodeFrame';
export { FlowMinimap } from './FlowMinimap';
export type { FlowMinimapColors, FlowMinimapProps } from './FlowMinimap';
export { DotGrid, DOT_SPACING, readDotsPreference, useDotsPreference, writeDotsPreference } from './dots';
export type { DotGridProps } from './dots';
export { useWheelZoom, wheelZoomFactor, zoomAtPointer } from './zoom';
export type { WheelZoomOptions, ZoomView } from './zoom';
export {
  ARROW_HALF_WIDTH,
  ARROW_LENGTH,
  CORNER_RADIUS,
  FAN_TRUNK_GAP,
  LABEL_BESIDE_GAP,
  LABEL_CHAR_WIDTH,
  LABEL_PILL_HEIGHT,
  LABEL_PILL_PADDING,
  LOOP_CLEARANCE,
  arrowheadFor,
  choosePorts,
  edgeLabelBox,
  roundedPath,
  routeEdge,
  trunkCoordinate,
} from './routing';
export type { Arrowhead, EdgeRoute, RouteEnd, RouteOptions } from './routing';
export { planLines } from './planLines';
export type { LinePlan, PlanNode } from './planLines';
export { BUNDLE_LANE_GAP_HORIZONTAL, BUNDLE_LANE_GAP_VERTICAL, planBundles } from './bundles';
export type { BundleCandidate, BundleSlot } from './bundles';
export { labelCandidates, pillSize, placeLabels } from './labels';
export type { LabelRequest } from './labels';
export { SMALL_CHAR_WIDTH, TITLE_CHAR_WIDTH, estimateWidth, fitLines } from './textFit';
export type { FittedText, LineWidths } from './textFit';
export { segmentHitsRect } from './routing';
export { computeBoundaryPoint, computeOutPortOffset, nodeCenter, portPoint } from './shapes';
export type { NodeShapeKind } from './shapes';
export {
  NUDGE_STEP,
  NUDGE_STEP_COARSE,
  computeCenterScroll,
  computeContentSize,
  computeFit,
  computeMinimapTransform,
  computeNodeBounds,
  minimapPointToContent,
  nodeRect,
  nodesInRect,
  nudgePositions,
  rectFromPoints,
  rectsIntersect,
  translatePositions,
} from './geometry';
export type { FitResult, MinimapTransform, ViewportSize } from './geometry';
export { clientToSvgPoint, nodeIdAtClientPoint } from './svgCoordinates';
export { NODE_HEIGHT, NODE_WIDTH } from './types';
export type { LayoutDirection, NodePosition, Point, PortSide, Rect, ShapeKind, Size } from './types';
