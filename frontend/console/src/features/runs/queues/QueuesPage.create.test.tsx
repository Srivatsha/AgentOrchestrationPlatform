/**
 * File: QueuesPage.create.test.tsx
 * Added by build-console-module-tests. The Queues page's create flow and project scope with `IQueueClient`
 * faked (never the network): create sends the trimmed name, the retry count and the URL project scope;
 * a failure keeps the dialog open with the API message; the list is read for the URL scope; a queue row
 * expands to its items panel.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueuesPage } from './QueuesPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { FakeQueueClient } from '@/shared/test/fakeClients';
import type { WorkQueueSummary } from '@/shared/api/IQueueClient';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

const QUEUE: WorkQueueSummary = {
  queueId: 'q1',
  name: 'invoices',
  projectId: 'p-9',
  maxRetries: 3,
  createdAt: '2026-11-07T00:00:00Z',
  newCount: 2,
  inProgressCount: 0,
  successfulCount: 0,
  failedCount: 0,
  abandonedCount: 0,
};

/** Renders the page at a URL over a recording fake. */
function renderPage(client: FakeQueueClient, url = '/queues') {
  render(
    <MemoryRouter initialEntries={[url]}>
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ queueClient: client }}>
          <QueuesPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('QueuesPage create and scope', () => {
  it('creates with the trimmed name, the retry count and the URL project scope', async () => {
    const client = new FakeQueueClient([QUEUE]);
    renderPage(client, '/queues?projectId=p-9');
    fireEvent.click(await screen.findByRole('button', { name: /new work queue/i }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/name/i), { target: { value: '  claims  ' } });
    fireEvent.change(within(dialog).getByLabelText(/retries/i), { target: { value: '5' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create work queue' }));
    await waitFor(() => expect(client.argsOf('createQueue')).toEqual([['claims', 5, 'p-9']]));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('keeps the dialog open and shows the API message when create fails', async () => {
    const client = new FakeQueueClient([QUEUE]);
    client.failOn.createQueue = new ApiError('A queue with that name already exists.', 400, 'validation');
    renderPage(client);
    fireEvent.click(await screen.findByRole('button', { name: /new work queue/i }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/name/i), { target: { value: 'invoices' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create work queue' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('already exists');
  });

  it('reads the list for the URL project scope', async () => {
    const scoped = new FakeQueueClient([QUEUE]);
    renderPage(scoped, '/queues?projectId=p-9');
    await screen.findByText('invoices');
    expect(scoped.argsOf('listQueues')[0]).toEqual(['p-9']);
  });

  it('expands a queue row to its items panel and reads that queue items', async () => {
    const client = new FakeQueueClient([QUEUE]);
    renderPage(client);
    fireEvent.click(await screen.findByRole('button', { name: /invoices/ }));
    await waitFor(() => expect(client.argsOf('listItems').length).toBeGreaterThan(0));
    expect(client.argsOf('listItems')[0][0]).toBe('q1');
  });
});
