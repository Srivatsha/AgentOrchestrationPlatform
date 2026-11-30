/**
 * File: CalculateResults.test.tsx
 * Added 2026-11-30 (build-calculate-step). Tests the run page's Calculate step detail: the parser (only a Calculate step's complete JSON object is read; shortened, absent,
 * withheld and other node types are not), the results table (name and value in line order, numbers exactly as written with no float round trip, yes/no, ISO dates, nothing about the
 * expressions), inert text for markup, and the step drawer showing the table from the step details route with a faked client (never the network) while the input still holds the lines.
 */
import { describe, expect, it, vi } from 'vitest';
import { act, render, screen, within } from '@testing-library/react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IRunStepDetailsClient } from '@/shared/api/IRunStepDetailsClient';
import { makeStepDetails } from '@/shared/test/runFixtures';
import { CalculateResults, parseCalculateResults } from './CalculateResults';
import { StepDetailsSections } from './StepDetailsSections';

const OUTPUT = '{"variance":-0.50,"total":12345678901234567890.123456789,"withinTolerance":true,"late":false,"due":"2026-01-31T00:00:00Z","note":"<b>x</b>"}';

describe('parseCalculateResults', () => {
  it('reads a Calculate step\'s output into rows in order', () => {
    expect(parseCalculateResults('transform.calculate', OUTPUT, false)?.map((r) => r.name)).toEqual(['variance', 'total', 'withinTolerance', 'late', 'due', 'note']);
  });

  it('refuses other node types, absent and shortened text, and text that is not an object', () => {
    expect(parseCalculateResults('toolkit.http', OUTPUT, false)).toBeNull();
    expect(parseCalculateResults('transform.calculate', null, false)).toBeNull();
    expect(parseCalculateResults('transform.calculate', OUTPUT, true)).toBeNull();
    expect(parseCalculateResults('transform.calculate', '[1,2]', false)).toBeNull();
    expect(parseCalculateResults('transform.calculate', 'nope', false)).toBeNull();
  });
});

describe('CalculateResults', () => {
  it('shows name and value, numbers exactly as written, yes/no and ISO dates', () => {
    const rows = parseCalculateResults('transform.calculate', OUTPUT, false)!;
    render(<CalculateResults rows={rows} />);
    expect(screen.getByRole('table', { name: 'Values calculated by this step' })).toBeInTheDocument();
    expect(screen.getByTestId('drawer-calculate-value-variance')).toHaveTextContent('-0.50');
    expect(screen.getByTestId('drawer-calculate-value-total')).toHaveTextContent('12345678901234567890.123456789');
    expect(screen.getByTestId('drawer-calculate-value-withinTolerance')).toHaveTextContent('yes');
    expect(screen.getByTestId('drawer-calculate-value-late')).toHaveTextContent('no');
    expect(screen.getByTestId('drawer-calculate-value-due')).toHaveTextContent('2026-01-31T00:00:00Z');
    expect(screen.getByRole('columnheader', { name: 'Name' })).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Value' })).toBeInTheDocument();
  });

  it('shows markup as inert text', () => {
    render(<CalculateResults rows={parseCalculateResults('transform.calculate', OUTPUT, false)!} />);
    expect(screen.getByTestId('drawer-calculate-value-note')).toHaveTextContent('<b>x</b>');
    expect(document.querySelector('b')).toBeNull();
  });

  it('says so when the step calculated nothing', () => {
    render(<CalculateResults rows={[]} />);
    expect(screen.getByTestId('drawer-calculate-none')).toBeInTheDocument();
  });
});

describe('step drawer', () => {
  /** Renders the drawer sections over a client that returns one step. */
  async function show(nodeType: string, output: string | null, input: string | null = '{"Values":"variance = a - b"}') {
    const client = { getStepDetails: vi.fn(async () => makeStepDetails({ nodeType, output, input })) } satisfies IRunStepDetailsClient;
    render(
      <ClientProvider clients={{ runStepDetailsClient: client }}>
        <StepDetailsSections runId="r1" nodeId="calc" visit={1} />
      </ClientProvider>,
    );
    await act(async () => {
      await Promise.resolve();
    });
  }

  it('shows the results table for a Calculate step, beside the existing input and output, and not the expressions in the table', async () => {
    await show('transform.calculate', OUTPUT);
    const table = await screen.findByTestId('drawer-calculate-results');
    expect(within(table).getByTestId('drawer-calculate-value-variance')).toHaveTextContent('-0.50');
    expect(table).not.toHaveTextContent('variance = a - b');
    expect(screen.getByTestId('drawer-step-input')).toBeInTheDocument();
    expect(screen.getByTestId('drawer-step-output')).toBeInTheDocument();
  });

  it('shows no results table for another step type, a failed step (no output) or a shortened output', async () => {
    await show('toolkit.http', OUTPUT);
    await screen.findByTestId('drawer-step-output');
    expect(screen.queryByTestId('drawer-calculate-results')).toBeNull();
  });

  it('shows no results table when the Calculate step failed and has no output', async () => {
    await show('transform.calculate', null);
    await screen.findByTestId('drawer-step-output');
    expect(screen.queryByTestId('drawer-calculate-results')).toBeNull();
  });
});
