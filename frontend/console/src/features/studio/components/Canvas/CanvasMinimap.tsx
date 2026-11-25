// File: CanvasMinimap.tsx
// Studio's minimap: the flow-canvas package's FlowMinimap dressed in the Console's design-token colours.
// All behaviour (scroll mirroring, click and drag to pan, the viewport rectangle) is in the package; this
// wrapper only supplies colours (token CSS variables, so a theme change needs no edit here) and the label.

import type { RefObject } from 'react';
import { FlowMinimap, type FlowMinimapColors, type NodePosition } from '@flow-canvas';

/** The minimap's colours as design-token variables (light and dark come from the token file). */
const MINIMAP_COLORS: FlowMinimapColors = {
  background: 'var(--color-surface)',
  border: 'var(--color-border)',
  node: 'var(--color-ink-soft)',
  selectedNode: 'var(--color-accent)',
  viewport: 'var(--color-accent)',
};

/** Props for the minimap. */
export interface CanvasMinimapProps {
  readonly positions: ReadonlyMap<string, NodePosition>;
  readonly selectedNodeIds: ReadonlySet<string>;
  readonly zoom: number;
  /** The page's scrolling canvas viewport. */
  readonly scrollRef: RefObject<HTMLDivElement | null>;
}

/**
 * Renders the minimap with Studio's colours and label.
 *
 * Steps:
 * 1. Pass the positions, selection, zoom and scroller straight through to the package component.
 * 2. Add the token colours and the Studio accessible name.
 */
export function CanvasMinimap({ positions, selectedNodeIds, zoom, scrollRef }: CanvasMinimapProps) {
  return (
    <FlowMinimap
      positions={positions}
      selectedNodeIds={selectedNodeIds}
      zoom={zoom}
      scrollRef={scrollRef}
      colors={MINIMAP_COLORS}
      ariaLabel="Workflow minimap. Click or drag to pan the canvas."
    />
  );
}
