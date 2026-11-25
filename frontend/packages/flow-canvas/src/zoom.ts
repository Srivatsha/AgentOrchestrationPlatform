// File: zoom.ts
// Wheel and pinch zoom for a scrolling canvas viewport. Ctrl+wheel (Cmd+wheel on a Mac) and a trackpad
// pinch (the browser reports it as a wheel event with ctrlKey set) zoom toward the pointer, so the spot
// under the cursor stays put. A plain wheel keeps scrolling the viewport natively, and Shift+wheel
// scrolls sideways. The listener is non-passive and sits on the viewport element only, so the browser's
// own page zoom is stopped only while the pointer is over the canvas.
//
// The zoom VALUE belongs to the host (it also has buttons and a Fit command); this file reports the
// new value through `onZoomChange` and moves the scroll position to keep the pointer anchored.

import { useEffect, useLayoutEffect, useRef, type RefObject } from 'react';

/** How strongly one wheel unit changes the zoom (the zoom is multiplied by exp(-delta * this)). */
const WHEEL_ZOOM_SENSITIVITY = 0.01;
/** A single event never changes the zoom by more than this many wheel units (a mouse notch is about 100). */
const MAX_WHEEL_DELTA = 60;
/** Firefox reports wheel deltas in lines; one line is about this many pixels. */
const LINE_HEIGHT_PX = 16;

/** The view state the zoom maths needs: the zoom factor and the scroll offsets, in CSS pixels. */
export interface ZoomView {
  readonly zoom: number;
  readonly scrollLeft: number;
  readonly scrollTop: number;
}

/**
 * Computes the zoom and scroll position after zooming toward a pointer.
 *
 * Steps:
 * 1. Clamp the requested zoom to [minZoom, maxZoom] and round it to a whole percent, so the zoom label stays a clean number.
 * 2. Find the canvas point under the pointer at the current zoom: (scroll + pointer) / zoom.
 * 3. Choose the new scroll offsets that put that same canvas point back under the pointer at the new zoom: point * newZoom - pointer, never negative.
 */
export function zoomAtPointer(
  view: ZoomView,
  requestedZoom: number,
  pointer: { readonly x: number; readonly y: number },
  limits: { readonly minZoom: number; readonly maxZoom: number },
): ZoomView {
  const zoom = Math.round(Math.min(limits.maxZoom, Math.max(limits.minZoom, requestedZoom)) * 100) / 100;
  const contentX = (view.scrollLeft + pointer.x) / view.zoom;
  const contentY = (view.scrollTop + pointer.y) / view.zoom;
  return {
    zoom,
    scrollLeft: Math.max(0, contentX * zoom - pointer.x),
    scrollTop: Math.max(0, contentY * zoom - pointer.y),
  };
}

/**
 * Turns a wheel event's vertical delta into a zoom multiplier (below 1 zooms out, above 1 zooms in).
 *
 * Steps:
 * 1. Convert line deltas to pixels.
 * 2. Clamp the delta so a fast flick cannot jump the zoom.
 * 3. Wheel up (negative delta) zooms in: factor = exp(-delta * sensitivity).
 */
export function wheelZoomFactor(deltaY: number, deltaMode: number): number {
  const pixels = deltaMode === 1 ? deltaY * LINE_HEIGHT_PX : deltaY;
  const clamped = Math.max(-MAX_WHEEL_DELTA, Math.min(MAX_WHEEL_DELTA, pixels));
  return Math.exp(-clamped * WHEEL_ZOOM_SENSITIVITY);
}

/** Options for {@link useWheelZoom}. */
export interface WheelZoomOptions {
  /** The scrolling viewport that contains the canvas; the listener is attached to this element only. */
  readonly viewportRef: RefObject<HTMLElement | null>;
  readonly zoom: number;
  readonly onZoomChange: (zoom: number) => void;
  readonly minZoom: number;
  readonly maxZoom: number;
}

/**
 * Wires Ctrl/Cmd+wheel and pinch zoom (toward the pointer) and Shift+wheel sideways scrolling onto a viewport.
 *
 * Steps:
 * 1. Keep the latest zoom and callbacks in a ref, so the listener always sees current values.
 * 2. On a wheel event with ctrlKey or metaKey: stop the browser's page zoom and the scroll, compute the new zoom and scroll with `zoomAtPointer`, report the zoom, and remember the scroll to apply once the canvas has resized.
 *    A burst of events before React re-renders builds on the remembered view, not the stale DOM.
 * 3. On a Shift+wheel with no sideways delta: scroll sideways by the vertical delta. A plain wheel is left alone, so it scrolls and never zooms.
 * 4. After the zoom commits (layout effect), apply the remembered scroll position.
 */
export function useWheelZoom({ viewportRef, zoom, onZoomChange, minZoom, maxZoom }: WheelZoomOptions): void {
  const latest = useRef({ zoom, onZoomChange, minZoom, maxZoom });
  latest.current = { zoom, onZoomChange, minZoom, maxZoom };
  const pending = useRef<ZoomView | null>(null);

  useEffect(() => {
    const element = viewportRef.current;
    if (!element) return;

    /** Handles one wheel event on the viewport. */
    const onWheel = (event: WheelEvent) => {
      if (event.ctrlKey || event.metaKey) {
        event.preventDefault();
        const { zoom: currentZoom, onZoomChange: report, minZoom: lo, maxZoom: hi } = latest.current;
        const base: ZoomView = pending.current ?? { zoom: currentZoom, scrollLeft: element.scrollLeft, scrollTop: element.scrollTop };
        const box = element.getBoundingClientRect();
        const next = zoomAtPointer(base, base.zoom * wheelZoomFactor(event.deltaY, event.deltaMode), { x: event.clientX - box.left, y: event.clientY - box.top }, { minZoom: lo, maxZoom: hi });
        if (next.zoom === base.zoom) return;
        pending.current = next;
        report(next.zoom);
        return;
      }
      if (event.shiftKey && event.deltaX === 0 && event.deltaY !== 0) {
        event.preventDefault();
        element.scrollLeft += event.deltaY;
      }
    };

    element.addEventListener('wheel', onWheel, { passive: false });
    return () => element.removeEventListener('wheel', onWheel);
    // No dependency list on purpose: the viewport element can appear after the first render (a host that shows
    // a loading message first), so the listener is re-attached each render. Adding and removing it is cheap.
  });

  useLayoutEffect(() => {
    const element = viewportRef.current;
    const view = pending.current;
    if (!element || !view) return;
    // Whatever zoom committed (ours, or one chosen by a button meanwhile), the remembered view is spent.
    pending.current = null;
    if (view.zoom !== zoom) return;
    element.scrollLeft = view.scrollLeft;
    element.scrollTop = view.scrollTop;
  }, [zoom, viewportRef]);
}
