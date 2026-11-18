// File: runBadgeStyle.ts
// How each run-overlay state is drawn, shared by the canvas node (NodeShape.tsx) and the legend
// (RunGraphLegend.tsx) so the two can never disagree. Colours are design-token utility classes only. The ring
// dash pattern and the glyph carry each state without colour, so the overlay reads in greyscale and for
// colour-blind viewers: done solid + tick, running solid + play, waiting for approval long dashes + person,
// waiting on a timer short dashes + clock, retrying dash-dot + circular arrow, failed thick + cross,
// cancelled dotted + stop square, not reached dashed + faded + dash.
// Updated 2026-11-11 (owner decision): running uses the blue info tone, matching the Running badge, so red
// means only the brand accent and errors.

import type { RunNodeOverlay } from '../../domain/runs/runOverlay';

/** Token classes, ring pattern and glyph per overlay state. Colours are token utilities only; the dash pattern and glyph carry the state without colour. */
export const RUN_BADGE: Record<RunNodeOverlay, { fill: string; ring: string; dash: string | undefined; pulse: boolean; glyph: string; filledGlyph: boolean }> = {
  done: { fill: 'fill-success', ring: 'stroke-success', dash: undefined, pulse: false, glyph: 'M-3,0.2 L-1,2.4 L3.2,-2.4', filledGlyph: false },
  running: { fill: 'fill-info', ring: 'stroke-info', dash: undefined, pulse: true, glyph: 'M-2.5,-3 L3,0 L-2.5,3 Z', filledGlyph: true },
  failed: { fill: 'fill-danger', ring: 'stroke-danger', dash: undefined, pulse: false, glyph: 'M-2.6,-2.6 L2.6,2.6 M2.6,-2.6 L-2.6,2.6', filledGlyph: false },
  'waiting-approval': {
    fill: 'fill-warning',
    ring: 'stroke-warning',
    dash: '8 4',
    pulse: true,
    glyph: 'M0,-1.2 m-1.7,0 a1.7,1.7 0 1 0 3.4,0 a1.7,1.7 0 1 0 -3.4,0 M-3.4,4 a3.4,3 0 0 1 6.8,0',
    filledGlyph: false,
  },
  'waiting-timer': { fill: 'fill-warning', ring: 'stroke-warning', dash: '2 3', pulse: false, glyph: 'M0,-3.2 L0,0.4 L2.4,2', filledGlyph: false },
  retrying: {
    fill: 'fill-warning',
    ring: 'stroke-warning',
    dash: '6 2 2 2',
    pulse: true,
    glyph: 'M3,-0.5 A3.2,3.2 0 1 0 2.2,2.4 M3.6,-3.4 L3,-0.5 L0.6,-1.6',
    filledGlyph: false,
  },
  cancelled: { fill: 'fill-ink-muted', ring: 'stroke-ink-muted', dash: '1 4', pulse: false, glyph: 'M-2.6,-2.6 H2.6 V2.6 H-2.6 Z', filledGlyph: true },
  'not-reached': { fill: 'fill-ink-muted', ring: 'stroke-ink-muted', dash: '4 3', pulse: false, glyph: 'M-3,0 L3,0', filledGlyph: false },
};

