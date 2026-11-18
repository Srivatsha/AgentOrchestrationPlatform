/**
 * File: RunGraphLegend.tsx
 * The key to the run canvas: one entry per overlay state (drawn with the same ring pattern and glyph as the
 * node, from runBadgeStyle.ts) plus the two edge styles. A state is never explained by colour alone: each
 * entry shows its glyph and ring pattern, and carries its name and a one-line meaning as text.
 */
import { RUN_BADGE } from '@/features/studio/components/Canvas/runBadgeStyle';
import { RUN_OVERLAY_HINT, RUN_OVERLAY_LABEL, RUN_OVERLAY_ORDER, type RunNodeOverlay } from '@/features/studio/domain/runs/runOverlay';

/**
 * One legend swatch: a small rounded box with the state's ring pattern and its glyph badge.
 * @param state The overlay state to draw.
 */
function Swatch({ state }: { state: RunNodeOverlay }) {
  const b = RUN_BADGE[state];
  return (
    <svg width="34" height="22" viewBox="0 0 34 22" aria-hidden="true" className={state === 'not-reached' ? 'opacity-60' : ''}>
      <rect x="1.5" y="1.5" width="31" height="19" rx="5" fill="none" className={b.ring} strokeWidth={state === 'failed' ? 3 : 2} strokeDasharray={b.dash} />
      <g transform="translate(25, 7)">
        <circle r="5.5" className={b.fill} />
        <g transform="scale(0.6)">
          <path d={b.glyph} className={b.filledGlyph ? 'fill-surface stroke-surface' : 'stroke-surface'} fill={b.filledGlyph ? undefined : 'none'} strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
        </g>
      </g>
    </svg>
  );
}

/**
 * Renders the legend as a labelled list.
 * @param states Which states to list; defaults to all eight.
 * @returns A compact legend with a labelled region role.
 */
export function RunGraphLegend({ states = RUN_OVERLAY_ORDER }: { states?: readonly RunNodeOverlay[] }) {
  return (
    <section aria-label="Graph legend" data-testid="run-graph-legend" className="rounded-md border border-border bg-surface px-3 py-2 text-xs shadow-sm">
      <ul className="flex flex-wrap gap-x-4 gap-y-1.5">
        {states.map((state) => (
          <li key={state} className="flex items-center gap-1.5 text-ink" data-testid={`legend-${state}`} title={RUN_OVERLAY_HINT[state]}>
            <Swatch state={state} />
            <span>{RUN_OVERLAY_LABEL[state]}</span>
          </li>
        ))}
        <li className="flex items-center gap-1.5 text-ink" data-testid="legend-edge-taken" title="The run travelled this connection.">
          <svg width="34" height="10" viewBox="0 0 34 10" aria-hidden="true">
            <path d="M2,5 H30" className="stroke-accent" strokeWidth="3" fill="none" />
          </svg>
          <span>Path taken</span>
        </li>
        <li className="flex items-center gap-1.5 text-ink" data-testid="legend-edge-untaken" title="The run did not use this connection.">
          <svg width="34" height="10" viewBox="0 0 34 10" aria-hidden="true">
            <path d="M2,5 H30" className="stroke-ink-muted" strokeWidth="1.25" strokeDasharray="5 4" fill="none" />
          </svg>
          <span>Path not taken</span>
        </li>
      </ul>
    </section>
  );
}
