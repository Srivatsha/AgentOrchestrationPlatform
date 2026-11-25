// File: zoom.test.tsx
// Proves wheel zoom: the zoom stays inside its bounds, the point under the pointer stays fixed,
// Ctrl/Cmd+wheel (and pinch) zoom, a plain wheel does not, and Shift+wheel scrolls sideways.

import { useRef, useState } from 'react';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { useWheelZoom, wheelZoomFactor, zoomAtPointer } from './zoom';

const limits = { minZoom: 0.4, maxZoom: 2 };

describe('zoomAtPointer', () => {
  it('keeps the canvas point under the pointer fixed', () => {
    const view = { zoom: 1, scrollLeft: 100, scrollTop: 50 };
    const pointer = { x: 200, y: 120 };
    const next = zoomAtPointer(view, 1.5, pointer, limits);
    // Canvas point under the pointer before: ((100 + 200) / 1, (50 + 120) / 1).
    expect((next.scrollLeft + pointer.x) / next.zoom).toBeCloseTo(300, 5);
    expect((next.scrollTop + pointer.y) / next.zoom).toBeCloseTo(170, 5);
  });

  it('clamps to the 40% and 200% bounds', () => {
    const view = { zoom: 1, scrollLeft: 0, scrollTop: 0 };
    expect(zoomAtPointer(view, 5, { x: 0, y: 0 }, limits).zoom).toBe(2);
    expect(zoomAtPointer(view, 0.01, { x: 0, y: 0 }, limits).zoom).toBe(0.4);
  });

  it('never scrolls to a negative offset', () => {
    const next = zoomAtPointer({ zoom: 1, scrollLeft: 0, scrollTop: 0 }, 0.5, { x: 300, y: 300 }, limits);
    expect(next.scrollLeft).toBe(0);
    expect(next.scrollTop).toBe(0);
  });
});

describe('wheelZoomFactor', () => {
  it('zooms in for a wheel up and out for a wheel down, with a capped step', () => {
    expect(wheelZoomFactor(-10, 0)).toBeGreaterThan(1);
    expect(wheelZoomFactor(10, 0)).toBeLessThan(1);
    expect(wheelZoomFactor(-100000, 0)).toBeCloseTo(Math.exp(0.6), 5);
  });
});

/** A scrolling box wired to useWheelZoom, showing the zoom it was given. */
function Harness({ start = 1 }: { start?: number }) {
  const ref = useRef<HTMLDivElement>(null);
  const [zoom, setZoom] = useState(start);
  useWheelZoom({ viewportRef: ref, zoom, onZoomChange: setZoom, ...limits });
  return (
    <div ref={ref} data-testid="viewport">
      <span data-testid="zoom">{zoom}</span>
    </div>
  );
}

describe('useWheelZoom', () => {
  it('zooms in on Ctrl+wheel up and stops the browser page zoom', () => {
    render(<Harness />);
    const notPrevented = fireEvent.wheel(screen.getByTestId('viewport'), { deltaY: -40, ctrlKey: true, clientX: 10, clientY: 10 });
    expect(notPrevented).toBe(false);
    expect(Number(screen.getByTestId('zoom').textContent)).toBeGreaterThan(1);
  });

  it('zooms on Cmd+wheel as well (pinch arrives as ctrlKey; Cmd as metaKey)', () => {
    render(<Harness />);
    fireEvent.wheel(screen.getByTestId('viewport'), { deltaY: 40, metaKey: true });
    expect(Number(screen.getByTestId('zoom').textContent)).toBeLessThan(1);
  });

  it('never goes past the bounds, however far the wheel turns', () => {
    render(<Harness />);
    const viewport = screen.getByTestId('viewport');
    for (let i = 0; i < 60; i += 1) fireEvent.wheel(viewport, { deltaY: -100, ctrlKey: true });
    expect(screen.getByTestId('zoom').textContent).toBe('2');
    for (let i = 0; i < 120; i += 1) fireEvent.wheel(viewport, { deltaY: 100, ctrlKey: true });
    expect(screen.getByTestId('zoom').textContent).toBe('0.4');
  });

  it('leaves a plain wheel alone: it scrolls and does not zoom', () => {
    render(<Harness />);
    const notPrevented = fireEvent.wheel(screen.getByTestId('viewport'), { deltaY: -100 });
    expect(notPrevented).toBe(true);
    expect(screen.getByTestId('zoom').textContent).toBe('1');
  });

  it('scrolls sideways on Shift+wheel instead of zooming', () => {
    render(<Harness />);
    const viewport = screen.getByTestId('viewport');
    fireEvent.wheel(viewport, { deltaY: 70, shiftKey: true });
    expect(screen.getByTestId('zoom').textContent).toBe('1');
    expect(viewport.scrollLeft).toBe(70);
  });
});
