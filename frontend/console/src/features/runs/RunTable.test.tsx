/**
 * File: RunTable.test.tsx
 * Proves the run table leads with what a person recognises (workflow name, version, project,
 * trigger, status) and keeps the GUID secondary, that each row is a real keyboard-reachable link to
 * the run's detail route (carrying where Back should return to), and that a requested cancel shows as
 * a fact next to the real status, never as a status of its own.
 */
import { describe, expect, it } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { RunTable } from './RunTable';
import { makeRun } from '@/shared/test/runFixtures';

describe('RunTable', () => {
  it('renders workflow name, version, project, trigger and status, with the run id secondary', () => {
    const run = makeRun();
    render(
      <MemoryRouter>
        <RunTable runs={[run]} />
      </MemoryRouter>,
    );
    const link = screen.getByRole('link', { name: 'Claims intake' });
    expect(link).toHaveAttribute('href', `/runs/${run.runId}`);
    expect(screen.getByText('v3')).toBeInTheDocument();
    expect(screen.getByText('Claims')).toBeInTheDocument();
    expect(screen.getByText('Manual')).toBeInTheDocument();
    expect(screen.getByText('Running')).toBeInTheDocument();
    // The GUID is present but is not the link text.
    expect(screen.getByText(run.runId)).toBeInTheDocument();
  });

  it('shows a Started by column between Status and Started, with the label as given and a dash when unknown', () => {
    render(
      <MemoryRouter>
        <RunTable
          runs={[
            makeRun({ runId: 'run-a', startedBy: { kind: 'Person', label: 'Priya Nair · Run again', isRerun: true } }),
            makeRun({ runId: 'run-b', startedBy: null }),
          ]}
        />
      </MemoryRouter>,
    );
    const headers = screen.getAllByRole('columnheader').map((h) => h.textContent);
    expect(headers.indexOf('Started by')).toBe(headers.indexOf('Status') + 1);
    expect(headers.indexOf('Started')).toBe(headers.indexOf('Started by') + 1);
    expect(within(screen.getByTestId('run-row-run-a')).getByTestId('run-started-by')).toHaveTextContent(/^Priya Nair · Run again$/);
    expect(within(screen.getByTestId('run-row-run-b')).getByTestId('run-started-by')).toHaveTextContent('—');
  });

  it('hides the Project column when the list is already scoped to one project', () => {
    render(
      <MemoryRouter>
        <RunTable runs={[makeRun()]} hideProject />
      </MemoryRouter>,
    );
    expect(screen.queryByRole('columnheader', { name: 'Project' })).toBeNull();
  });

  it('shows "Cancellation requested" as a fact on a live run and never a "Cancelling" status', () => {
    render(
      <MemoryRouter>
        <RunTable runs={[makeRun({ cancellationRequested: true })]} />
      </MemoryRouter>,
    );
    expect(screen.getByText('Cancellation requested')).toBeInTheDocument();
    expect(screen.queryByText(/cancelling/i)).toBeNull();
  });

  it('does not show the cancellation fact once the run is final', () => {
    render(
      <MemoryRouter>
        <RunTable runs={[makeRun({ status: 'Cancelled', cancellationRequested: true, completedAt: new Date() })]} />
      </MemoryRouter>,
    );
    expect(screen.queryByText('Cancellation requested')).toBeNull();
  });

  it('names a run whose workflow was deleted instead of leaving a blank', () => {
    render(
      <MemoryRouter>
        <RunTable runs={[makeRun({ workflowName: null, workflowDeleted: true })]} />
      </MemoryRouter>,
    );
    expect(screen.getByRole('link', { name: 'Deleted workflow' })).toBeInTheDocument();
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

describe('RunTable same-named workflows', () => {
  it('shows each run\'s own project so identical workflow names stay distinguishable', () => {
    const a = makeRun({ runId: 'run-a', workflowName: 'Intake', projectName: 'Claims' });
    const b = makeRun({ runId: 'run-b', workflowName: 'Intake', projectName: 'Underwriting' });
    render(
      <MemoryRouter>
        <RunTable runs={[a, b]} />
      </MemoryRouter>,
    );
    expect(screen.getAllByText('Intake')).toHaveLength(2);
    expect(within(screen.getByTestId('run-row-run-a')).getByTestId('run-project')).toHaveTextContent('Claims');
    expect(within(screen.getByTestId('run-row-run-b')).getByTestId('run-project')).toHaveTextContent('Underwriting');
  });
});
