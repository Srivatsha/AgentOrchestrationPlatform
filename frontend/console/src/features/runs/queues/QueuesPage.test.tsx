/**
 * File: QueuesPage.test.tsx
 * Added 2026-11-08 (build-queue-operations). Component tests for the Queues page with `IQueueClient`
 * faked: loading, empty, error and 403 states for the queue list, and the abandoned count beside the
 * other per-status counts.
 * Updated 2026-11-11 (build-user-docs): the page's "?" link points at its guide page.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { ALL_CODES, AuthContextTestHarness, codesFor } from '@/features/auth/testHarness';
import { QueuesPage } from './QueuesPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { IQueueClient, WorkQueueSummary } from '@/shared/api/IQueueClient';

/** Builds a queue summary with sensible defaults. */
function queue(over: Partial<WorkQueueSummary>): WorkQueueSummary {
  return {
    queueId: 'q1',
    name: 'invoices',
    projectId: null,
    maxRetries: 3,
    createdAt: '2026-11-07T00:00:00Z',
    newCount: 0,
    inProgressCount: 0,
    successfulCount: 0,
    failedCount: 0,
    abandonedCount: 0,
    ...over,
  };
}

/** Renders the page over a fake client. */
function renderPage(listQueues: IQueueClient['listQueues'], codes: readonly string[] = ALL_CODES) {
  const client = { listQueues, createQueue: vi.fn(), listItems: vi.fn(), requeueItem: vi.fn(), addItem: vi.fn() } as IQueueClient;
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ queueClient: client }}>
          <QueuesPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('QueuesPage', () => {
  it('has a "?" help link to the queues guide page', () => {
    renderPage(async () => []);
    expect(screen.getByRole('link', { name: 'Help for this page' })).toHaveAttribute('href', '/help/queues');
  });

  it('shows loading then the empty state', async () => {
    renderPage(async () => []);
    expect(screen.getByText('Loading queues…')).toBeInTheDocument();
    expect(await screen.findByText(/No queues yet/)).toBeInTheDocument();
  });

  it('shows an error alert', async () => {
    renderPage(async () => { throw new ApiError('Down', 503, 'service-unavailable'); });
    expect((await screen.findByRole('alert')).textContent).toBe('Down');
  });

  it('shows a 403 from the server as an alert', async () => {
    renderPage(async () => { throw new ApiError('Forbidden', 403, 'forbidden'); });
    expect((await screen.findByRole('alert')).textContent).toBe('Forbidden');
  });

  it('shows failed and abandoned counts only when above zero', async () => {
    renderPage(async () => [queue({ failedCount: 2, abandonedCount: 4 }), queue({ queueId: 'q2', name: 'orders' })]);
    expect(await screen.findByText('4 abandoned')).toBeInTheDocument();
    expect(screen.getByText('2 failed')).toBeInTheDocument();
    expect(screen.getAllByText(/abandoned/)).toHaveLength(1);
  });
});

describe('QueuesPage permission gating', () => {
  it('shows New queue to a user who may create queues, with no read-only note', async () => {
    renderPage(async () => [], codesFor('queue.create'));
    await screen.findByText(/No queues yet/);
    expect(screen.getByRole('button', { name: /new queue/i })).toBeInTheDocument();
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
  });

  it('hides New queue and shows a read-only note to a user who may not', async () => {
    renderPage(async () => [], []);
    await screen.findByText(/No queues yet/);
    expect(screen.queryByRole('button', { name: /new queue/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('toolbar', { name: 'Queue actions' })).not.toBeInTheDocument();
    expect(screen.getByRole('note')).toHaveTextContent(/do not allow creating/);
  });
});
