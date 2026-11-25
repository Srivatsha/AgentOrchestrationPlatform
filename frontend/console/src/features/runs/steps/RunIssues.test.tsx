/**
 * File: RunIssues.test.tsx
 * Tests of the totals strip and the Issues list: a run with no agents shows 0 and $0.00, severity chips and counts, the three actions
 * (Go to step calls back, How to fix shows the fix inline, Show full opens the full payload), and the list is hidden when empty.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { RunIssuesList, RunTotalsStrip } from './RunIssues';
import { makeIssue, makeStepsClient } from './stepsFixtures';

describe('RunTotalsStrip', () => {
  it('shows 0 model calls and $0.00 for a run with no agents', () => {
    render(<RunTotalsStrip totals={{ steps: 4, agentSteps: 0, modelCalls: 0, costUsd: 0, durationMs: 4200 }} />);
    expect(screen.getByTestId('run-total-steps')).toHaveTextContent('4');
    expect(screen.getByTestId('run-total-agent-steps')).toHaveTextContent('0');
    expect(screen.getByTestId('run-total-model-calls')).toHaveTextContent('0');
    expect(screen.getByTestId('run-total-cost')).toHaveTextContent('$0.00');
    expect(screen.getByTestId('run-total-duration')).toHaveTextContent('4.2 s');
  });

  it('shows the cost with two decimals', () => {
    render(<RunTotalsStrip totals={{ steps: 1, agentSteps: 1, modelCalls: 5, costUsd: 1.2345, durationMs: 1000 }} />);
    expect(screen.getByTestId('run-total-cost')).toHaveTextContent('$1.23');
  });
});

describe('RunIssuesList', () => {
  it('renders nothing when there are no issues', () => {
    const { container } = render(<RunIssuesList runId="r" issues={[]} onGoToStep={vi.fn()} />);
    expect(container).toBeEmptyDOMElement();
  });

  it('shows severity chips, a count above one, and Go to step calls back with the issue', () => {
    const onGoToStep = vi.fn();
    const issue = makeIssue({ count: 3 });
    render(
      <RunIssuesList
        runId="r"
        issues={[issue, makeIssue({ severity: 'Warning', message: 'Not saved', action: 'goToStep' }), makeIssue({ severity: 'Note', message: 'Near limit', action: 'goToStep' })]}
        onGoToStep={onGoToStep}
      />,
    );
    expect(screen.getByText('Error').getAttribute('data-tone')).toBe('danger');
    expect(screen.getByText('Warning').getAttribute('data-tone')).toBe('warning');
    expect(screen.getByText('Note').getAttribute('data-tone')).toBe('neutral');
    expect(screen.getByLabelText('3 occurrences')).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Go to step' })[0]);
    expect(onGoToStep).toHaveBeenCalledWith(issue);
  });

  it('How to fix shows the fix text inline', () => {
    render(<RunIssuesList runId="r" issues={[makeIssue({ action: 'howToFix', fix: 'Configure the artifact store.' })]} onGoToStep={vi.fn()} />);
    expect(screen.queryByTestId('run-issue-fix')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'How to fix' }));
    expect(screen.getByTestId('run-issue-fix')).toHaveTextContent('Configure the artifact store.');
  });

  it('Show full opens the full payload of the tool call or step', async () => {
    const client = makeStepsClient();
    render(
      <ClientProvider clients={{ runStepsClient: client }}>
        <RunIssuesList runId="r" issues={[makeIssue({ action: 'showFull', toolCallIndex: 2, nodeId: 'ag', visit: 1 })]} onGoToStep={vi.fn()} />
      </ClientProvider>,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Show full' }));
    await waitFor(() => expect(client.getToolCallPayload).toHaveBeenCalledWith('r', 'ag', 2, 1, 'result', expect.anything()));
    expect(await screen.findByTestId('payload-dialog-json')).toHaveTextContent('"fullCall": true');
  });
});
