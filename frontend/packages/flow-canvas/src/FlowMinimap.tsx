// File: FlowMinimap.tsx
// A small overview of the whole graph pinned to a corner of the canvas viewport, with a rectangle
// showing which part is currently visible. Click or drag inside it to pan. On a graph bigger than
// the screen (or at high zoom) this is how an author keeps their bearings - the scroller alone gives
// no sense of where you are.
//
// It reads the scroller's live scroll/size through the `scrollRef` the page already owns instead of
// duplicating viewport state in React: scroll and resize events are the source of truth, mirrored
// into local state only to re-render the viewport rectangle. Panning writes scrollLeft/scrollTop
// back on that same element, so the native scrollbars, wheel, and this minimap can never disagree.
// Colours come from CSS variables with defaults (--flow-minimap-*), or from the `colors` prop.

import { useCallback, useEffect, useMemo, useState, type RefObject } from 'react';
import { computeContentSize, computeMinimapTransform, minimapPointToContent } from './geometry';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './types';

/** Minimap box size in CSS pixels. */
const MAP_WIDTH = 176;
const MAP_HEIGHT = 112;

/** Colours the minimap uses; each falls back to a CSS variable, then to a neutral default. */
export interface FlowMinimapColors {
  readonly background?: string;
  readonly border?: string;
  readonly node?: string;
  readonly selectedNode?: string;
  readonly viewport?: string;
}

/** Props for the minimap. */
export interface FlowMinimapProps {
  readonly colors?: FlowMinimapColors;
  /** Accessible name of the minimap. */
  readonly ariaLabel?: string;
  readonly positions: ReadonlyMap<string, NodePosition>;
  readonly selectedNodeIds: ReadonlySet<string>;
  readonly zoom: number;
  /** The page's scrolling canvas viewport. */
  readonly scrollRef: RefObject<HTMLDivElement | null>;
}

/** The scroller's live geometry (CSS px). */
interface ViewportState {
  readonly scrollLeft: number;
  readonly scrollTop: number;
  readonly clientWidth: number;
  readonly clientHeight: number;
}

/**
 * Renders the minimap.
 *
 * Steps:
 * 1. Mirror the scroller's scroll offset and client size into state (scroll + ResizeObserver), so
 *    the viewport rectangle tracks it.
 * 2. Scale the unscaled content (computeContentSize) uniformly into the fixed box and draw each node
 *    as a small rect (accent when selected) plus the viewport rectangle in content units
 *    (scroll / zoom).
 * 3. Pointer down/move on the box converts the point back to content space and centers the scroller
 *    there (pointer capture keeps a drag working when the cursor leaves the box).
 */
export function FlowMinimap({ positions, selectedNodeIds, zoom, scrollRef, colors = {}, ariaLabel = 'Minimap. Click or drag to pan the canvas.' }: FlowMinimapProps) {
  const background = colors.background ?? 'var(--flow-minimap-background, #ffffff)';
  const border = colors.border ?? 'var(--flow-minimap-border, #cbd5e1)';
  const nodeColor = colors.node ?? 'var(--flow-minimap-node, #64748b)';
  const selectedColor = colors.selectedNode ?? 'var(--flow-minimap-selected, #2563eb)';
  const viewportColor = colors.viewport ?? 'var(--flow-minimap-viewport, #2563eb)';
  const [viewport, setViewport] = useState<ViewportState>({ scrollLeft: 0, scrollTop: 0, clientWidth: 0, clientHeight: 0 });

  useEffect(() => {
    const scroller = scrollRef.current;
    if (!scroller) return;
    /** Copies the canvas scroll position and size into state, so the minimap viewport box follows them. */
    const sync = () =>
      setViewport({ scrollLeft: scroller.scrollLeft, scrollTop: scroller.scrollTop, clientWidth: scroller.clientWidth, clientHeight: scroller.clientHeight });
    sync();
    scroller.addEventListener('scroll', sync, { passive: true });
    const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(sync) : null;
    observer?.observe(scroller);
    return () => {
      scroller.removeEventListener('scroll', sync);
      observer?.disconnect();
    };
  }, [scrollRef]);

  // Zooming changes the scrollable size without firing 'scroll' necessarily - re-sync on zoom/positions too.
  useEffect(() => {
    const scroller = scrollRef.current;
    if (!scroller) return;
    setViewport({ scrollLeft: scroller.scrollLeft, scrollTop: scroller.scrollTop, clientWidth: scroller.clientWidth, clientHeight: scroller.clientHeight });
  }, [zoom, positions, scrollRef]);

  const content = useMemo(() => computeContentSize(positions), [positions]);
  const transform = useMemo(() => computeMinimapTransform(content, { width: MAP_WIDTH, height: MAP_HEIGHT }), [content]);

  const panTo = useCallback(
    (event: React.PointerEvent<HTMLDivElement>) => {
      const scroller = scrollRef.current;
      if (!scroller) return;
      const box = event.currentTarget.getBoundingClientRect();
      const target = minimapPointToContent({ x: event.clientX - box.left, y: event.clientY - box.top }, transform);
      scroller.scrollTo({
        left: Math.max(0, target.x * zoom - scroller.clientWidth / 2),
        top: Math.max(0, target.y * zoom - scroller.clientHeight / 2),
      });
    },
    [scrollRef, transform, zoom],
  );

  const view = {
    x: viewport.scrollLeft / zoom,
    y: viewport.scrollTop / zoom,
    width: viewport.clientWidth / zoom,
    height: viewport.clientHeight / zoom,
  };

  return (
    <div
      role="img"
      aria-label={ariaLabel}
      data-testid="canvas-minimap"
      style={{ width: MAP_WIDTH, height: MAP_HEIGHT, cursor: 'pointer', touchAction: 'none', overflow: 'hidden', borderRadius: 6, border: `1px solid ${border}`, background }}
      onPointerDown={(e) => {
        e.currentTarget.setPointerCapture(e.pointerId);
        panTo(e);
      }}
      onPointerMove={(e) => {
        if (e.currentTarget.hasPointerCapture(e.pointerId)) panTo(e);
      }}
      onPointerUp={(e) => {
        if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
      }}
    >
      <svg width={MAP_WIDTH} height={MAP_HEIGHT} aria-hidden="true">
        <g transform={`translate(${transform.offsetX}, ${transform.offsetY}) scale(${transform.scale})`}>
          {Array.from(positions, ([nodeId, p]) => (
            <rect
              key={nodeId}
              x={p.x}
              y={p.y}
              width={NODE_WIDTH}
              height={NODE_HEIGHT}
              rx={10}
              fill={selectedNodeIds.has(nodeId) ? selectedColor : nodeColor}
            />
          ))}
          {viewport.clientWidth > 0 && (
            <rect
              x={view.x}
              y={view.y}
              width={view.width}
              height={view.height}
              fill="none"
              stroke={viewportColor}
              strokeWidth={2 / transform.scale}
              data-testid="minimap-viewport"
            />
          )}
        </g>
      </svg>
    </div>
  );
}
