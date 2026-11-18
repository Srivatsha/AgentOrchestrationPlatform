/**
 * File: ProjectUsageTab.test.tsx
 * Added 2026-11-12 (build-llm-provider-settings). The project "Usage" tab: it asks for the project, the default
 * last-30-day range and the chosen grouping, renders rows and the totals row, validates the range before any
 * request, and is gated on usage.view. Also checks the real HTTP client's query string.
 */
import { describe, expect, it } from 'vitest';
import { render, screen, waitFor, within, fireEvent } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { http, HttpResponse } from 'msw';
import { ProjectUsageTab } from './ProjectUsageTab';
import { daysAgo, isoDay, rangeError } from './UsageReportView';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ApiError } from '@/shared/api/errors';
import { HttpUsageClient } from '@/shared/api/HttpUsageClient';
import { mockServer } from '@/shared/api/mocks/server';
import { FakeUsageClient } from '@/shared/test/fakeLlmClients';

const PROJECT = '22222222-2222-2222-2222-222222222222';

/** Renders the tab for a user holding `codes`. */
function renderTab(usage: FakeUsageClient, codes: string[] = ['usage.view']) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ usageClient: usage }}>
          <ProjectUsageTab projectId={PROJECT} />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('ProjectUsageTab', () => {
  it('requests this project, by model, over the last 30 days by default', async () => {
    const usage = new FakeUsageClient();
    renderTab(usage);
    await waitFor(() => expect(usage.queries).toHaveLength(1));
    expect(usage.queries[0]).toEqual({ from: daysAgo(29), to: isoDay(new Date()), projectId: PROJECT, groupBy: ['model'] });
  });

  it('renders the rows and a totals row', async () => {
    renderTab(new FakeUsageClient());
    const table = await screen.findByRole('table', { name: 'Usage by model' });
    expect(within(table).getByText('anthropic claude-model-a')).toBeInTheDocument();
    expect(within(table).getByText('1,200')).toBeInTheDocument();
    const total = within(table).getByRole('row', { name: /Total/ });
    expect(within(total).getByText('2,000')).toBeInTheDocument();
    expect(within(total).getByText('500')).toBeInTheDocument();
    expect(within(total).getByText('$0.0101')).toBeInTheDocument();
    expect(within(total).getByText('6')).toBeInTheDocument();
  });

  it('switches to by user and re-queries', async () => {
    const usage = new FakeUsageClient();
    renderTab(usage);
    await screen.findByRole('table', { name: 'Usage by model' });
    await userEvent.click(screen.getByRole('tab', { name: 'By user' }));
    await waitFor(() => expect(usage.queries.at(-1)?.groupBy).toEqual(['user']));
  });

  it('uses the dates the user picks', async () => {
    const usage = new FakeUsageClient();
    renderTab(usage);
    await screen.findByRole('table', { name: 'Usage by model' });
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-10-01' } });
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-10-31' } });
    await waitFor(() => expect(usage.queries.at(-1)).toMatchObject({ from: '2026-10-01', to: '2026-10-31' }));
  });

  it('refuses a range over 366 days or backwards without sending a request', async () => {
    const usage = new FakeUsageClient();
    renderTab(usage);
    await screen.findByRole('table', { name: 'Usage by model' });
    const before = usage.queries.length;
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2020-01-01' } });
    expect(await screen.findByText(/at most 366 days/)).toBeInTheDocument();
    expect(usage.queries.length).toBe(before);
    expect(rangeError('2026-11-12', '2026-11-01')).toMatch(/on or before/);
    expect(rangeError('2026-01-01', '2026-12-31')).toBeNull();
  });

  it('is hidden behind usage.view: a note and no request without it', () => {
    const usage = new FakeUsageClient();
    renderTab(usage, []);
    expect(screen.getByRole('note')).toHaveTextContent('do not allow viewing LLM usage');
    expect(usage.queries).toHaveLength(0);
  });

  it('shows a read-only note when the server answers 403', async () => {
    const usage = new FakeUsageClient();
    usage.failWith = new ApiError('Forbidden', 403, 'forbidden');
    renderTab(usage);
    expect(await screen.findByText('Your personas do not allow viewing usage.')).toBeInTheDocument();
  });

  it('shows an empty state when there is no usage', async () => {
    const usage = new FakeUsageClient();
    usage.report = { ...usage.report, rows: [], totals: { promptTokens: 0, completionTokens: 0, costUsd: 0, callCount: 0 } };
    renderTab(usage);
    expect(await screen.findByText('No usage in this range')).toBeInTheDocument();
  });
});

describe('HttpUsageClient', () => {
  it('builds the query string with from, to, projectId and groupBy', async () => {
    let url = '';
    mockServer.use(
      http.get('/api/v1/usage', ({ request }) => {
        url = request.url;
        return HttpResponse.json({ from: 'a', to: 'b', groupBy: ['project', 'model'], rows: [], totals: { promptTokens: 0, completionTokens: 0, costUsd: 0, callCount: 0 } });
      }),
    );
    await new HttpUsageClient().getUsage({ from: '2026-10-01', to: '2026-10-31', projectId: PROJECT, groupBy: ['project', 'model'] });
    const q = new URL(url).searchParams;
    expect(q.get('from')).toBe('2026-10-01');
    expect(q.get('to')).toBe('2026-10-31');
    expect(q.get('projectId')).toBe(PROJECT);
    expect(q.get('groupBy')).toBe('project,model');
  });
});
