/**
 * File: DashboardPage.test.tsx
 * Added 2026-11-08 (build-platform-dashboard, cycle 2). The Dashboard with a faked dashboard client:
 * the "Recorded sessions" wording, project id passed to getSummary only when a project is selected,
 * the "All projects" note on the tenant-wide cards, abandoned/average rendering (including null),
 * and a 404 for the selected project shown as an error rather than a crash.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { DashboardPage, formatProcessingTime } from './DashboardPage';
import { ClientProvider } from '../clients/ClientProvider';
import { SelectedProjectProvider } from '../projects/ProjectContext';
import { ApiError } from '../api/errors';
import type { DashboardSummary, IDashboardClient } from '../api/IDashboardClient';

/** Builds a summary with the given queue overrides. */
function makeSummary(queues: Partial<DashboardSummary['queues']> = {}): DashboardSummary {
  return {
    runs: { queued: 1, running: 2, paused: 3, completed: 4, failed: 5, cancelled: 0, successRatePercent: 44 },
    approvals: { pendingCount: 3, breachedCount: 0, medianResolutionMinutes: 12 },
    queues: { newCount: 1, inProgressCount: 2, successfulCount: 3, failedCount: 4, abandonedCount: 7, averageProcessingSeconds: 200, ...queues },
    cost: { totalCostUsd: 1.5, totalPromptTokens: 1, totalCompletionTokens: 1, callCount: 9 },
    agentActivity: { activeSessionCount: 6, totalSessionCountInWindow: 10 },
  };
}

/** Renders the page with a faked client and an optionally pre-selected project. */
function renderPage(getSummary: IDashboardClient['getSummary'], projectId: string | null) {
  localStorage.clear();
  if (projectId) localStorage.setItem('console.selectedProjectId', projectId);
  const dashboardClient = { getSummary } as unknown as IDashboardClient;
  render(
    <MemoryRouter>
      <SelectedProjectProvider>
        <ClientProvider clients={{ dashboardClient }}>
          <DashboardPage />
        </ClientProvider>
      </SelectedProjectProvider>
    </MemoryRouter>,
  );
}

describe('DashboardPage', () => {
  it('says Recorded sessions and never Agent sessions or agent activity', async () => {
    renderPage(vi.fn(async () => makeSummary()), null);
    expect(await screen.findByText('Recorded sessions')).toBeTruthy();
    expect(screen.getByText('10 started in window')).toBeTruthy();
    expect(screen.queryByText(/agent sessions/i)).toBeNull();
    expect(screen.queryByText(/agent activity/i)).toBeNull();
  });

  it('passes no project id and shows no scope notes when none is selected', async () => {
    const getSummary = vi.fn(async () => makeSummary());
    renderPage(getSummary, null);
    await screen.findByText('Recorded sessions');
    expect(getSummary).toHaveBeenCalledWith(7, null);
    expect(screen.queryAllByTestId('stat-scope')).toHaveLength(0);
  });

  it('passes the selected project and marks the other cards All projects', async () => {
    const getSummary = vi.fn(async () => makeSummary());
    renderPage(getSummary, 'p-1');
    await screen.findByText('Recorded sessions');
    expect(getSummary).toHaveBeenCalledWith(7, 'p-1');
    expect(screen.getAllByText('All projects')).toHaveLength(6);
    expect(screen.getAllByText('Selected project')).toHaveLength(2);
  });

  it('renders abandoned and average processing time', async () => {
    renderPage(vi.fn(async () => makeSummary()), null);
    expect(await screen.findByText(/2 in progress · 7 abandoned/)).toBeTruthy();
    expect(screen.getByText(/4 failed · avg 3m 20s/)).toBeTruthy();
  });

  it('renders a dash when the average is null', async () => {
    renderPage(vi.fn(async () => makeSummary({ averageProcessingSeconds: null })), null);
    expect(await screen.findByText(/4 failed · avg —/)).toBeTruthy();
  });

  it('shows a 404 for the selected project as an alert', async () => {
    renderPage(vi.fn(async () => { throw new ApiError('Project not found.', 404, 'not-found'); }), 'gone');
    await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('Project not found.'));
  });
});

describe('formatProcessingTime', () => {
  it('formats seconds, minutes and hours', () => {
    expect(formatProcessingTime(null)).toBe('—');
    expect(formatProcessingTime(45.4)).toBe('45s');
    expect(formatProcessingTime(200)).toBe('3m 20s');
    expect(formatProcessingTime(3900)).toBe('1h 5m');
  });
});
