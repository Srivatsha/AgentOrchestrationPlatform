// File: SimulationPanel.tsx
// Renders a dry-run's step trace. Every line is explicitly labeled "SIMULATED" - this chunk's own
// Do-not boundary ("never a real connector, never a real credential") must be legible to the
// person running it, not just true in the code: nobody should be able to mistake this trace for a
// real run's timeline.
// Updated 2026-11-08 (build-console-design-system review): Run uses the shared small button.
// Updated 2026-11-19 (build-browser-engine): a note says browser tools use a fake browser in dry runs.

import type { SimulationResult } from '../../domain/simulation/IGraphSimulator';

/** Props for the panel. */
export interface SimulationPanelProps {
  readonly result: SimulationResult | null;
  readonly onRun: () => void;
}

const HALTED_REASON_LABEL: Record<SimulationResult['haltedReason'], string> = {
  'reached-terminal': 'Reached a terminal node.',
  'safety-ceiling-exceeded': 'Stopped: exceeded the simulator\'s safety ceiling without reaching a terminal (the graph may have an unbounded cycle).',
  'dead-end': 'Stopped: reached a node with no matching outgoing edge.',
  'invalid-start': 'Could not start: startNodeId does not reference a real node.',
};

/** Renders the "Run Simulation" control and, once run, the step-by-step trace. */
export function SimulationPanel({ result, onRun }: SimulationPanelProps) {
  return (
    <div className="flex flex-col gap-3 p-3" data-testid="simulation-panel">
      <div className="flex items-center justify-between">
        <h2 className="text-xs uppercase tracking-wide text-ink-soft font-semibold">Simulation (dry run)</h2>
        <button type="button" onClick={onRun} className="btn-secondary btn-sm">
          Run simulation
        </button>
      </div>

      {result && (
        <>
          <p className="text-xs text-ink-muted" role="status">
            SIMULATED — every step below is a mocked outcome; no real connector, LLM, or approver was called. {HALTED_REASON_LABEL[result.haltedReason]}
          </p>
          <p className="text-xs text-ink-muted" data-testid="simulation-browser-note">
            A step that uses a browser tool runs against a fake browser in a dry run: no real browser starts, no page is opened and no screenshot is taken.
          </p>
          <ol className="flex flex-col gap-1">
            {result.steps.map((step, i) => (
              <li
                key={`${step.nodeId}-${step.visitNumber}-${i}`}
                className={`text-xs px-2 py-1 rounded-sm ${step.outcome === 'succeeded' ? 'bg-success-tint text-success' : 'bg-warning-tint text-warning'}`}
                data-testid={`simulation-step-${i}`}
              >
                #{i + 1} {step.nodeId} (visit {step.visitNumber}) — {step.outcome} — {step.summary}
                {step.bindings?.map((b) => (
                  <div key={b.property} className="mt-0.5 font-mono text-[11px] break-all" data-testid={`simulation-binding-${i}-${b.property}`}>
                    {b.status === 'mocked'
                      ? `${b.property} = ${b.mockedValue} (MOCKED values)`
                      : `${b.property}: would FAIL at runtime — ${b.problem}`}
                  </div>
                ))}
              </li>
            ))}
          </ol>
        </>
      )}
    </div>
  );
}
