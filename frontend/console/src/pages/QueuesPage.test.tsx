/**
 * File: QueuesPage.test.tsx
 * Added 2026-11-08 (build-queue-operations). Component tests for the Queues page with `IQueueClient`
 * faked: loading, empty, error and 403 states for the queue list, and the abandoned count beside the
 * other per-status counts.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { QueuesPage } from './QueuesPage';
import { ClientProvider } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { IQueueClient, WorkQueueSummary } from '../api/IQueueClient';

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
function renderPage(listQueues: IQueueClient['listQueues']) {
  const client = { listQueues, createQueue: vi.fn(), listItems: vi.fn(), requeueItem: vi.fn(), addItem: vi.fn() } as IQueueClient;
  render(
    <ClientProvider clients={{ queueClient: client }}>
      <QueuesPage />
    </ClientProvider>,
  );
}

describe('QueuesPage', () => {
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
