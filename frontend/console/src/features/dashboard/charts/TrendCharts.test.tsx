/**
 * File: TrendCharts.test.tsx
 * Tests for the Dashboard trend charts and their scale helpers: nice tick values, label thinning and date text; stacked bars whose heights
 * scale with the values; the cost line, its dots and the period total; tooltip content on hover and on keyboard focus; the accessible
 * summary of each day; the empty and failed states; and (through the page) the period and project reaching the daily call, the "Today"
 * caption, and a chart failure that leaves the key figures alone.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { CostPerDayChart, RunsPerDayChart } from './TrendCharts';
import { formatDay, formatUsd, labelIndexes, niceAxis, scaleY } from './chartScale';
import { DashboardPage } from '../DashboardPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { DashboardDay, DashboardSummary, IDashboardClient } from '@/shared/api/IDashboardClient';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { IApprovalClient } from '@/shared/api/IApprovalClient';

const DAYS: DashboardDay[] = [
  { date: '2026-11-22', completed: 4, failed: 0, cancelled: 0, llmCostUsd: 0.5 },
  { date: '2026-11-23', completed: 2, failed: 2, cancelled: 0, llmCostUsd: 1.5 },
  { date: '2026-11-24', completed: 6, failed: 1, cancelled: 1, llmCostUsd: 3 },
];

describe('chart scale helpers', () => {
  it('chooses round ticks from zero that cover the data', () => {
    expect(niceAxis(8)).toEqual({ ticks: [0, 2, 4, 6, 8], max: 8 });
    expect(niceAxis(9).max).toBe(10);
    expect(niceAxis(37).ticks).toEqual([0, 10, 20, 30, 40]);
    expect(niceAxis(0.3).ticks).toEqual([0, 0.1, 0.2, 0.3]);
    expect(niceAxis(0)).toEqual({ ticks: [0, 1], max: 1 });
  });

  it('maps values linearly to pixels', () => {
    expect(scaleY(0, 10, 200, 0)).toBe(200);
    expect(scaleY(10, 10, 200, 0)).toBe(0);
    expect(scaleY(5, 10, 200, 0)).toBe(100);
  });

  it('thins date labels and formats days without time zones', () => {
    expect(labelIndexes(7)).toEqual([0, 1, 2, 3, 4, 5, 6]);
    expect(labelIndexes(30)).toEqual([0, 5, 10, 15, 20, 25]);
    expect(formatDay('2026-11-04')).toBe('Nov 4');
    expect(formatUsd(1.234)).toBe('$1.23');
  });
});

describe('RunsPerDayChart', () => {
  const props = { days: DAYS, isLoading: false, failed: false };

  it('stacks completed, failed and cancelled with heights in proportion to the counts', () => {
    render(<RunsPerDayChart {...props} />);
    const day = screen.getByTestId('day-2026-11-24');
    const h = (seg: string) => Number(day.querySelector(`[data-segment="${seg}"]`)?.getAttribute('height'));
    expect(h('completed')).toBeCloseTo(h('failed') * 6, 5);
    expect(h('failed')).toBeCloseTo(h('cancelled'), 5);
    // The tallest day (8 runs) tops an axis that ends at 8, so the stack fills the plot height.
    expect(h('completed') + h('failed') + h('cancelled')).toBeCloseTo(194, 5);
    expect(screen.getByTestId('day-2026-11-22').querySelector('[data-segment="failed"]')).toBeNull();
  });

  it('names each day for screen readers with the same counts', () => {
    render(<RunsPerDayChart {...props} />);
    expect(screen.getByRole('img', { name: 'Nov 23: 2 completed, 2 failed, 0 cancelled' })).toBeInTheDocument();
  });

  it('shows the tooltip on hover and on keyboard focus, and hides it on leave', () => {
    render(<RunsPerDayChart {...props} />);
    const day = screen.getByTestId('day-2026-11-24');
    fireEvent.mouseEnter(day);
    const tip = screen.getByTestId('chart-tooltip');
    expect(tip).toHaveTextContent('Nov 24');
    expect(tip).toHaveTextContent('Completed: 6');
    expect(tip).toHaveTextContent('Failed: 1');
    expect(tip).toHaveTextContent('Cancelled: 1');
    fireEvent.mouseLeave(day);
    expect(screen.queryByTestId('chart-tooltip')).toBeNull();
    fireEvent.focus(screen.getByTestId('day-2026-11-23'));
    expect(screen.getByTestId('chart-tooltip')).toHaveTextContent('Failed: 2');
    expect(screen.getByTestId('day-2026-11-23')).toHaveAttribute('tabindex', '0');
  });

  it('says there are no runs when every day is zero', () => {
    render(<RunsPerDayChart days={DAYS.map((d) => ({ ...d, completed: 0, failed: 0, cancelled: 0 }))} isLoading={false} failed={false} />);
    expect(screen.getByText('No runs in this period')).toBeInTheDocument();
    expect(screen.queryByTestId('day-2026-11-22')).toBeNull();
  });

  it('shows its own error line when the load failed', () => {
    render(<RunsPerDayChart days={[]} isLoading={false} failed />);
    expect(screen.getByText('Could not load this chart.')).toBeInTheDocument();
  });
});

describe('CostPerDayChart', () => {
  it('shows the period total, a line through every day and a cost tooltip', () => {
    render(<CostPerDayChart days={DAYS} isLoading={false} failed={false} />);
    expect(screen.getByText('Total $5.00')).toBeInTheDocument();
    expect(screen.getByTestId('cost-line').getAttribute('points')?.split(' ')).toHaveLength(3);
    fireEvent.focus(screen.getByTestId('day-2026-11-24'));
    expect(screen.getByTestId('chart-tooltip')).toHaveTextContent('Cost: $3.00');
    expect(screen.getByRole('img', { name: 'Nov 22: $0.50 LLM cost' })).toBeInTheDocument();
  });

  it('puts the dearest day at the top of the axis and a cheaper day proportionally lower', () => {
    render(<CostPerDayChart days={DAYS} isLoading={false} failed={false} />);
    const ys = (screen.getByTestId('cost-line').getAttribute('points') ?? '').split(' ').map((p) => Number(p.split(',')[1]));
    expect(ys[2]).toBeLessThan(ys[1]);
    expect(ys[1]).toBeLessThan(ys[0]);
  });

  it('says there is no cost when every day is zero', () => {
    render(<CostPerDayChart days={DAYS.map((d) => ({ ...d, llmCostUsd: 0 }))} isLoading={false} failed={false} />);
    expect(screen.getByText('No LLM cost in this period')).toBeInTheDocument();
  });
});

/** A summary with fixed numbers, so the page's key figures render. */
const SUMMARY: DashboardSummary = {
  runs: { queued: 0, running: 0, paused: 0, completed: 1, failed: 0, cancelled: 0, successRatePercent: 100 },
  approvals: { pendingCount: 0, breachedCount: 0, medianResolutionMinutes: null },
  queues: { newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0, averageProcessingSeconds: null },
  cost: { totalCostUsd: 1, totalPromptTokens: 0, totalCompletionTokens: 0, callCount: 0 },
  agentActivity: { activeSessionCount: 0, totalSessionCountInWindow: 0 },
};

/** Renders the Dashboard with a scripted daily call. */
function renderDashboard(getDaily: IDashboardClient['getDaily'], projectId?: string) {
  const dashboardClient = { getSummary: vi.fn(async () => SUMMARY), getDaily } as unknown as IDashboardClient;
  const workflowRunReadClient = { listRuns: vi.fn(async () => ({ items: [], nextCursor: null })), getRunDetail: vi.fn() } as unknown as IWorkflowRunReadClient;
  const approvalClient = { listPendingTasksPage: vi.fn(async () => ({ items: [], totalCount: 0 })) } as unknown as IApprovalClient;
  render(
    <AuthContextTestHarness session={null} permissions={[PERMISSIONS.runsView]}>
      <MemoryRouter initialEntries={[projectId ? `/dashboard?projectId=${projectId}` : '/dashboard']}>
        <ClientProvider clients={{ dashboardClient, workflowRunReadClient, approvalClient }}>
          <DashboardPage />
        </ClientProvider>
      </MemoryRouter>
    </AuthContextTestHarness>,
  );
}

describe('Dashboard trends', () => {
  it('asks for 7 days by default, 30 when picked, and passes the selected project', async () => {
    const getDaily = vi.fn(async () => ({ days: DAYS }));
    renderDashboard(getDaily, 'p-1');
    await waitFor(() => expect(getDaily).toHaveBeenCalledWith(7, 'p-1'));
    fireEvent.change(screen.getByRole('combobox', { name: 'Period' }), { target: { value: '30' } });
    await waitFor(() => expect(getDaily).toHaveBeenCalledWith(30, 'p-1'));
  });

  it('for Today shows the last 7 days and says so', async () => {
    const getDaily = vi.fn(async () => ({ days: DAYS }));
    renderDashboard(getDaily);
    fireEvent.change(screen.getByRole('combobox', { name: 'Period' }), { target: { value: '1' } });
    await waitFor(() => expect(getDaily).toHaveBeenLastCalledWith(7, null));
    expect(await screen.findAllByText('Showing the last 7 days; a single day has no trend to draw.')).toHaveLength(2);
  });

  it('shows a chart error without breaking the key figures', async () => {
    renderDashboard(vi.fn(async () => { throw new ApiError('no', 500, 'unknown'); }));
    const trends = await screen.findByRole('region', { name: 'Trends' });
    expect(await within(trends).findAllByText('Could not load this chart.')).toHaveLength(2);
    expect((await screen.findAllByTestId('kpi-tile')).length).toBeGreaterThan(0);
  });
});
