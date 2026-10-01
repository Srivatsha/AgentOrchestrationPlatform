/**
 * File: RunTable.test.tsx
 * Proves the run table renders a scannable row per run, each one a real keyboard-reachable link
 * to the run's detail route -- not a `div onClick`.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { RunTable } from './RunTable';
import type { RunSummary } from '../api/types';

const sampleRuns: RunSummary[] = [
  {
    runId: '0f420654-ddab-4ae9-b7af-233099a94048',
    status: 'Running',
    workflowVersionId: 'wf-1',
    startedAt: new Date('2026-01-01T00:00:00Z'),
    completedAt: null,
    outputPayloadJson: null,
  },
];

describe('RunTable', () => {
  it('renders one row per run with a link to its detail page', () => {
    render(
      <MemoryRouter>
        <RunTable runs={sampleRuns} />
      </MemoryRouter>,
    );
    const link = screen.getByRole('link', { name: sampleRuns[0].runId });
    expect(link).toHaveAttribute('href', `/runs/${sampleRuns[0].runId}`);
    expect(screen.getByText('Running')).toBeInTheDocument();
  });

  it('renders an empty state when there are no runs', () => {
    render(
      <MemoryRouter>
        <RunTable runs={[]} />
      </MemoryRouter>,
    );
    expect(screen.getByText('No runs to show.')).toBeInTheDocument();
  });
});
