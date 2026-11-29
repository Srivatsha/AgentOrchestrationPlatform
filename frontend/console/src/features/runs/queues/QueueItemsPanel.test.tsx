/**
 * File: QueueItemsPanel.test.tsx
 * Added 2026-11-08 (build-queue-operations). Component tests for the queue item list with `IQueueClient`
 * faked (never the network): loading, empty, error and 403 states; per-item error/time/retry columns;
 * re-queue only on Failed/Abandoned with 403 and 409 surfaced; add item; status filter and paging by
 * totalCount; the run link, attempt count and plain-text truncated last error (build-queue-consumer); polling merges by item without resetting page or filter; polling pauses on a hidden tab.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { afterEach, beforeEach, describe, expect, it, vi, type Mock } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueueItemsPanel } from './QueueItemsPanel';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ApiError } from '@/shared/api/errors';
import { QUEUE_ITEMS_POLL_MS } from '../hooks/useQueueItems';
import type { IQueueClient, QueueItemSummary, QueueItemsPage } from '@/shared/api/IQueueClient';

/** Builds an item with sensible defaults. */
function item(over: Partial<QueueItemSummary>): QueueItemSummary {
  return {
    itemId: 'i1',
    queueId: 'q1',
    statusName: 'New',
    priority: 0,
    reference: 'ref-1',
    retryCount: 0,
    createdAt: '2026-11-07T00:00:00Z',
    startedAt: null,
    endedAt: null,
    exceptionMessage: null,
    ...over,
  };
}

/** Wraps rows in the paged envelope. */
function pageOf(items: QueueItemSummary[], totalCount = items.length, page = 0): QueueItemsPage {
  return { items, totalCount, page, pageSize: 25 };
}

/** The fake client: every method is a vitest spy. */
type FakeClient = IQueueClient & { [K in keyof IQueueClient]: IQueueClient[K] & Mock };

/** Renders the panel over a fake client, as a user holding `permissions` (default: the queue permission); returns the client's spies. */
function renderPanel(over: Partial<IQueueClient> = {}, onChanged = vi.fn(), permissions: readonly string[] = [PERMISSIONS.queuesManage], url = '/runs?tab=queues') {
  const client = {
    listQueues: vi.fn(async () => []),
    createQueue: vi.fn(),
    listItems: vi.fn(async () => pageOf([])),
    requeueItem: vi.fn(async () => undefined),
    addItem: vi.fn(async () => ({ itemId: 'new' })),
    ...over,
  } as unknown as FakeClient;
  render(
    <MemoryRouter initialEntries={[url]}>
      <AuthContextTestHarness session={null} permissions={permissions}>
        <ClientProvider clients={{ queueClient: client }}>
          <QueueItemsPanel queueId="q1" onChanged={onChanged} />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
  return { client, onChanged };
}

/** Sets `document.hidden` and fires the event the browser would. */
function setHidden(hidden: boolean) {
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
  document.dispatchEvent(new Event('visibilitychange'));
}

afterEach(() => setHidden(false));

describe('QueueItemsPanel states', () => {
  it('shows loading, then the empty state', async () => {
    renderPanel();
    expect(screen.getByText('Loading items…')).toBeInTheDocument();
    expect(await screen.findByText('No items in this work queue yet.')).toBeInTheDocument();
  });

  it('shows an error alert when the load fails', async () => {
    renderPanel({ listItems: vi.fn(async () => { throw new ApiError('Boom', 500, 'unknown'); }) });
    expect((await screen.findByRole('alert')).textContent).toBe('Boom');
  });

  it('shows a permission message on 403', async () => {
    renderPanel({ listItems: vi.fn(async () => { throw new ApiError('Forbidden', 403, 'forbidden'); }) });
    expect((await screen.findByRole('alert')).textContent).toMatch(/do not have permission/i);
  });

  it('has the work queue columns and shows a failed item with its category, reason code and last error', async () => {
    renderPanel({
      listItems: vi.fn(async () =>
        pageOf([item({ statusName: 'Failed', retryCount: 3, lastRunId: 'run-1', exceptionMessage: 'Timeout calling ERP', category: 'System', reasonCode: 'ERP_UNREACHABLE', errorMessage: 'The ERP could not be reached.' })]),
      ),
    });
    const failure = await screen.findByTestId('item-failure');
    expect(failure).toHaveTextContent('System');
    expect(failure).toHaveTextContent('ERP_UNREACHABLE');
    expect(['Reference', 'Status', 'Batch', 'Added by', 'Result', 'Updated'].every((h) => screen.getByRole('columnheader', { name: h }))).toBe(true);
  });
});

describe('QueueItemsPanel re-queue', () => {
  const rows = [
    item({ itemId: 'a', reference: 'r-new', statusName: 'New' }),
    item({ itemId: 'b', reference: 'r-prog', statusName: 'InProgress' }),
    item({ itemId: 'c', reference: 'r-ok', statusName: 'Successful' }),
    item({ itemId: 'd', reference: 'r-failed', statusName: 'Failed' }),
    item({ itemId: 'e', reference: 'r-aband', statusName: 'Abandoned' }),
  ];

  it('offers re-queue only for Failed and Abandoned items', async () => {
    renderPanel({ listItems: vi.fn(async () => pageOf(rows)) });
    await screen.findByText('r-failed');
    expect(screen.getAllByRole('button', { name: /^Re-queue/ }).map((b) => b.getAttribute('aria-label'))).toEqual([
      'Re-queue r-failed',
      'Re-queue r-aband',
    ]);
  });

  it('re-queues, refreshes the list and tells the parent', async () => {
    const { client, onChanged } = renderPanel({ listItems: vi.fn(async () => pageOf(rows)) });
    await screen.findByText('r-failed');
    const calls = client.listItems.mock.calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'Re-queue r-failed' }));
    await waitFor(() => expect(client.requeueItem).toHaveBeenCalledWith('q1', 'd'));
    await waitFor(() => expect(onChanged).toHaveBeenCalled());
    await waitFor(() => expect(client.listItems.mock.calls.length).toBeGreaterThan(calls));
  });

  it('surfaces a 403', async () => {
    renderPanel({
      listItems: vi.fn(async () => pageOf(rows)),
      requeueItem: vi.fn(async () => { throw new ApiError('Forbidden', 403, 'forbidden'); }),
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Re-queue r-failed' }));
    expect((await screen.findByRole('alert')).textContent).toMatch(/do not have permission/);
  });

  it('surfaces a 409 and refreshes', async () => {
    const { client } = renderPanel({
      listItems: vi.fn(async () => pageOf(rows)),
      requeueItem: vi.fn(async () => { throw new ApiError('Conflict', 409, 'already-resolved'); }),
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Re-queue r-aband' }));
    expect((await screen.findByRole('alert')).textContent).toMatch(/no longer Failed or Abandoned/);
    await waitFor(() => expect(client.listItems.mock.calls.length).toBeGreaterThan(1));
  });
});

describe('QueueItemsPanel add item', () => {
  it('adds an item with content, reference and priority, then refreshes', async () => {
    const { client, onChanged } = renderPanel();
    await screen.findByText('No items in this work queue yet.');
    fireEvent.click(screen.getByRole('button', { name: /add item/i }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Content (JSON)'), { target: { value: '{"a":1}' } });
    fireEvent.change(within(dialog).getByLabelText(/Reference/), { target: { value: ' inv-9 ' } });
    fireEvent.change(within(dialog).getByLabelText('Priority'), { target: { value: '5' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add item' }));
    await waitFor(() => expect(client.addItem).toHaveBeenCalledWith('q1', '{"a":1}', 'inv-9', 5));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(onChanged).toHaveBeenCalled();
  });

  it('rejects non-JSON content without calling the client', async () => {
    const { client } = renderPanel();
    await screen.findByText('No items in this work queue yet.');
    fireEvent.click(screen.getByRole('button', { name: /add item/i }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Content (JSON)'), { target: { value: '{nope' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add item' }));
    expect(within(dialog).getByRole('alert').textContent).toMatch(/valid JSON/);
    expect(client.addItem).not.toHaveBeenCalled();
  });

  it('keeps the dialog open and shows a 403', async () => {
    renderPanel({ addItem: vi.fn(async () => { throw new ApiError('Forbidden', 403, 'forbidden'); }) });
    await screen.findByText('No items in this work queue yet.');
    fireEvent.click(screen.getByRole('button', { name: /add item/i }));
    const dialog = screen.getByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add item' }));
    expect((await within(dialog).findByRole('alert')).textContent).toMatch(/do not have permission/);
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
});

describe('QueueItemsPanel filter and paging', () => {
  it('pages by totalCount and sends the page index', async () => {
    const listItems = vi.fn(async (_q: string, page: number) => pageOf([item({ itemId: `p${page}`, reference: `page-${page}` })], 60, page));
    renderPanel({ listItems });
    await screen.findByText('page-0');
    expect(screen.getByText('Page 1 of 3')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await screen.findByText('page-1');
    expect(listItems).toHaveBeenLastCalledWith('q1', 1, 25, null);
    expect(screen.getByText('Page 2 of 3')).toBeInTheDocument();
  });

  it('filters by status, returns to page one, and shows a filtered empty state', async () => {
    const listItems = vi.fn(async (_q: string, page: number, _s: number, status?: string | null) =>
      status ? pageOf([], 0, 0) : pageOf([item({ itemId: `p${page}`, reference: `page-${page}` })], 60, page),
    );
    renderPanel({ listItems });
    await screen.findByText('page-0');
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await screen.findByText('page-1');
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Failed' } });
    await screen.findByText('No Failed items in this work queue.');
    expect(listItems).toHaveBeenLastCalledWith('q1', 0, 25, 'Failed');
  });
});

/** A promise whose resolution the test controls. */
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => { resolve = r; });
  return { promise, resolve };
}

describe('QueueItemsPanel stale responses', () => {
  /**
   * Builds a listItems fake: the first call resolves at once, later calls wait on the returned deferreds
   * in call order. Lets a test make an older request finish after a newer one.
   */
  function sequenced() {
    const later: ReturnType<typeof deferred<QueueItemsPage>>[] = [];
    let calls = 0;
    const listItems = vi.fn(async (_q: string, page: number) => {
      calls += 1;
      if (calls === 1) return pageOf([item({ itemId: 'first', reference: 'first-load' })], 60, page);
      const d = deferred<QueueItemsPage>();
      later.push(d);
      return d.promise;
    });
    return { listItems, later };
  }

  it('keeps page 1 when the page 0 response arrives after it', async () => {
    const { listItems, later } = sequenced();
    renderPanel({ listItems });
    await screen.findByText('first-load');
    // A poll for page 0 goes out and stays in flight.
    await act(async () => { setHidden(false); });
    expect(later).toHaveLength(1);
    // The user moves to page 1; that request is newer.
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => expect(later).toHaveLength(2));
    await act(async () => { later[1].resolve(pageOf([item({ itemId: 'p1', reference: 'page-1-row' })], 60, 1)); });
    expect(await screen.findByText('page-1-row')).toBeInTheDocument();
    // The older page 0 response lands last and must be ignored.
    await act(async () => { later[0].resolve(pageOf([item({ itemId: 'p0', reference: 'page-0-row' })], 60, 0)); });
    expect(screen.getByText('page-1-row')).toBeInTheDocument();
    expect(screen.queryByText('page-0-row')).toBeNull();
    expect(screen.getByText('Page 2 of 3')).toBeInTheDocument();
  });

  it('keeps the new filter rows when the old filter response arrives after it', async () => {
    const { listItems, later } = sequenced();
    renderPanel({ listItems });
    await screen.findByText('first-load');
    // A poll under the old (no) filter goes out and stays in flight.
    await act(async () => { setHidden(false); });
    expect(later).toHaveLength(1);
    // The user picks a filter; that request is newer.
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Failed' } });
    await waitFor(() => expect(later).toHaveLength(2));
    await act(async () => { later[1].resolve(pageOf([item({ itemId: 'f', reference: 'failed-row', statusName: 'Failed' })], 1, 0)); });
    expect(await screen.findByText('failed-row')).toBeInTheDocument();
    // The old-filter response lands last and must be ignored.
    await act(async () => { later[0].resolve(pageOf([item({ itemId: 'n', reference: 'unfiltered-row' })], 60, 0)); });
    expect(screen.getByText('failed-row')).toBeInTheDocument();
    expect(screen.queryByText('unfiltered-row')).toBeNull();
    expect(screen.getByLabelText('Status')).toHaveValue('Failed');
  });
});

describe('QueueItemsPanel polling', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  /** Advances the poll clock and lets resolved promises settle. */
  async function tick() {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(QUEUE_ITEMS_POLL_MS + 10);
    });
  }

  it('merges by item and keeps the user on their page and filter', async () => {
    let status = 'New';
    const listItems = vi.fn(async (_q: string, page: number, _s: number, filter?: string | null) =>
      pageOf([item({ itemId: 'x', reference: `page-${page}`, statusName: filter === 'Failed' ? 'Failed' : (status as 'New') })], 60, page),
    );
    renderPanel({ listItems });
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(screen.getByText('page-0')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Failed' } });
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(screen.getByText('page-1')).toBeInTheDocument();

    const before = listItems.mock.calls.length;
    status = 'Failed';
    await tick();
    expect(listItems.mock.calls.length).toBeGreaterThan(before);
    expect(listItems).toHaveBeenLastCalledWith('q1', 1, 25, 'Failed');
    expect(screen.getByText('Page 2 of 3')).toBeInTheDocument();
    expect(screen.getByLabelText('Status')).toHaveValue('Failed');
  });

  it('applies a changed item in place and keeps rows when a poll fails', async () => {
    let n = 0;
    const listItems = vi.fn(async () => {
      n += 1;
      if (n === 3) throw new ApiError('blip', 500, 'unknown');
      return pageOf([item({ itemId: 'x', reference: 'r', statusName: n === 1 ? 'InProgress' : 'Failed', exceptionMessage: n === 1 ? null : 'bad' })]);
    });
    renderPanel({ listItems });
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(within(screen.getByRole('table')).getByText('InProgress')).toBeInTheDocument();
    await tick();
    expect(within(screen.getByRole('table')).getByText('Failed')).toBeInTheDocument();
    await tick(); // the failing poll
    expect(screen.getByText('bad')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('does not poll while the tab is hidden and catches up when it is visible again', async () => {
    const { client } = renderPanel({ listItems: vi.fn(async () => pageOf([item({})])) });
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    setHidden(true);
    const before = client.listItems.mock.calls.length;
    await tick();
    await tick();
    expect(client.listItems.mock.calls.length).toBe(before);
    await act(async () => { setHidden(false); });
    expect(client.listItems.mock.calls.length).toBe(before + 1);
  });
});

describe('QueueItemsPanel permission gating', () => {
  const failed = item({ itemId: 'i-f', reference: 'r-failed', statusName: 'Failed' });

  it('shows Add item and Re-queue to a user with the queue permission', async () => {
    renderPanel({ listItems: vi.fn(async () => pageOf([failed])) }, vi.fn(), [PERMISSIONS.queuesManage]);
    expect(await screen.findByRole('button', { name: 'Re-queue r-failed' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /add item/i })).toBeInTheDocument();
  });

  it('hides Add item and Re-queue without the queue permission but still lists the items', async () => {
    renderPanel({ listItems: vi.fn(async () => pageOf([failed])) }, vi.fn(), [PERMISSIONS.runsView]);
    expect(await screen.findByText('r-failed')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /re-queue/i })).toBeNull();
    expect(screen.queryByRole('button', { name: /add item/i })).toBeNull();
  });
});

describe('QueueItemsPanel run link and last error', () => {
  it('links to the run that added the item keeping the project scope, with the workflow badge', async () => {
    renderPanel(
      { listItems: vi.fn(async () => pageOf([item({ itemId: 'i-r', reference: 'inv-9', statusName: 'Successful', addedByRunId: 'run-77', addedBy: { runId: 'run-77', source: 'workflow' } })])) },
      vi.fn(),
      [PERMISSIONS.queuesManage],
      '/runs?tab=queues&projectId=p1',
    );
    const link = await screen.findByRole('link', { name: 'Open the run that added inv-9' });
    expect(link.getAttribute('href')).toBe('/runs/run-77?projectId=p1');
    expect(screen.getByTestId('item-added-by-i-r')).toHaveTextContent('Added by a workflow');
  });

  it('shows no link for an item no run added, and the Console badge for a Console item', async () => {
    renderPanel({ listItems: vi.fn(async () => pageOf([item({ itemId: 'i-n', addedBy: { runId: null, source: 'console' } })])) });
    await screen.findByTestId('item-added-by-i-n');
    expect(screen.queryByRole('link')).toBeNull();
    expect(screen.getByTestId('item-added-by-i-n')).toHaveTextContent('Added in the Console');
  });

  it('renders the last error as text, never HTML, truncated with an expand control', async () => {
    const long = '<img src=x onerror=alert(1)> ' + 'boom '.repeat(60);
    renderPanel({ listItems: vi.fn(async () => pageOf([item({ itemId: 'i-e', statusName: 'Failed', exceptionMessage: long })])) });
    const cell = await screen.findByTestId('item-error');
    expect(cell.querySelector('img')).toBeNull();
    expect(cell.textContent).toContain('<img src=x onerror=alert(1)>');
    expect(cell.textContent).toMatch(/…/);
    expect(cell.textContent).not.toContain(long);
    fireEvent.click(screen.getByRole('button', { name: 'Show more' }));
    expect(screen.getByTestId('item-error').textContent).toContain(long);
    expect(screen.getByRole('button', { name: 'Show less' })).toBeInTheDocument();
  });
});
