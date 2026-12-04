/**
 * File: RunDetailPage.steps.test.tsx
 * Page-level tests of the run readability additions (build-run-readability): header totals on every run (a run with no agents shows
 * 0 and $0.00), the Issues list hidden when empty, the tab strip keeping the graph view mounted, and "Go to step" on an issue switching
 * to the Steps tab and opening that row. Client interfaces are faked, never the network.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { RunDetailPage } from './RunDetailPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { PERMISSIONS } from '@/features/auth/permissions';
import { makeRun, makeTimeline } from '@/shared/test/runFixtures';
import type { RunStepsPageDto } from '@/shared/api/IRunStepsClient';
import { makeAgentItem, makeIssue, makeItem, makePage, makeStepsClient } from './steps/stepsFixtures';

const RUN_ID = '0f420654-ddab-4ae9-b7af-233099a94048';

/** Renders the page with a faked steps client. */
function renderPage(page: RunStepsPageDto) {
  const client = makeStepsClient(page);
  const session = { userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };
  render(
    <AuthContextTestHarness session={session} permissions={[PERMISSIONS.runsView]}>
      <ClientProvider
        clients={{
          workflowRunReadClient: { listRuns: vi.fn(), getRunDetail: vi.fn(async () => makeRun({ workflowVersionId: 'ver-1', workflowVersionNumber: 1 })) },
          runTimelineClient: { getTimeline: vi.fn(async () => makeTimeline()) },
          runStepsClient: client,
        }}
      >
        <MemoryRouter initialEntries={[`/runs/${RUN_ID}`]}>
          <Routes>
            <Route path="/runs/:runId" element={<RunDetailPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return client;
}

describe('Run page: totals, issues and the Steps tab', () => {
  it('shows 0 agent steps, 0 model calls and $0.00 for a run with no agents, and no Issues list', async () => {
    renderPage(makePage([makeItem()]));
    const totals = await screen.findByTestId('run-totals');
    expect(within(totals).getByTestId('run-total-agent-steps')).toHaveTextContent('0');
    expect(within(totals).getByTestId('run-total-model-calls')).toHaveTextContent('0');
    expect(within(totals).getByTestId('run-total-cost')).toHaveTextContent('$0.00');
    expect(screen.queryByTestId('run-issues')).toBeNull();
    expect(screen.getByTestId('run-split')).toBeInTheDocument();
  });

  it('Go to step switches to the Steps tab and opens that row and its tool call', async () => {
    const item = makeAgentItem(3, { nodeId: 'agent1', hasProblems: true });
    renderPage(makePage([makeItem({ nodeId: 'other' }), item], { issues: [makeIssue({ nodeId: 'agent1', toolCallIndex: 1, message: 'Refused call' })] }));
    expect(await screen.findByTestId('run-issues')).toBeInTheDocument();
    expect(screen.queryByTestId('run-steps')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Go to step' }));
    expect(await screen.findByTestId('run-steps')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /Steps/ })).toHaveAttribute('aria-selected', 'true');
    const toggle = screen.getByRole('button', { name: /agent1/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByRole('button', { name: /tool-1/ })).toHaveAttribute('aria-expanded', 'true');
    // The graph view stays mounted (hidden) so switching back is instant.
    expect(screen.getByTestId('run-split')).toBeInTheDocument();
  });

  it('names a delegated call by its readable name in Tool calls, and keeps the generated tool name for an ordinary call', async () => {
    const item = makeAgentItem(2, { nodeId: 'agent1', hasProblems: true });
    item.agent!.toolCalls[0].calleeName = 'Vendor checker';
    renderPage(makePage([item], { issues: [makeIssue({ nodeId: 'agent1', toolCallIndex: 1 })] }));
    await screen.findByTestId('run-issues');
    fireEvent.click(screen.getByRole('button', { name: 'Go to step' }));
    const calls = await screen.findAllByTestId('tool-call');
    const text = calls.map((c) => c.textContent ?? '').join('|');
    expect(text).toContain('Vendor checker');
    expect(text).not.toContain('tool-1');
    expect(text).toContain('tool-0');
  });

  it('keeps an expanded row open when the live read brings the same step again', async () => {
    const client = renderPage(makePage([makeItem()]));
    fireEvent.click(await screen.findByRole('tab', { name: /Steps/ }));
    const toggle = await screen.findByRole('button', { name: /fetch/ });
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(client.getSteps).toHaveBeenCalled();
  });
});
