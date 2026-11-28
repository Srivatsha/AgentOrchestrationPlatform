/**
 * File: WorkQueueItems.test.tsx
 * Added 2026-11-28 (build-queue-dispatch). Component tests for Runs > Work queues with `IQueueClient` faked (never the network): the list's columns (Reference, Status, Batch, Added by
 * with the run link and source badges, Result as "key: value" or a failure's Business or System badge and reason code, Updated), the Status, Batch and Category filters going to the
 * client, the item detail (platform-recorded facts, input metadata, attempts table, output, result-state messages, Copy JSON, plain-text values), and the Export CSV button
 * (a download with the current filters, the truncated note, an error message).
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { QueueItemDetail as Detail, QueueItemSummary } from '@/shared/api/IQueueClient';
import { FakeQueueClient } from '@/shared/test/fakeClients';
import { QueueItemsPanel } from './QueueItemsPanel';

const RUN_A = '7c1e0000-0000-4000-8000-000000000001';
const RUN_B = '91ab0000-0000-4000-8000-000000000002';
const RUN_C = '55d00000-0000-4000-8000-000000000003';

/** Builds an item with defaults. */
function item(over: Partial<QueueItemSummary>): QueueItemSummary {
  return { itemId: 'i1', queueId: 'q1', statusName: 'Successful', priority: 0, reference: 'INV-10421', retryCount: 0, createdAt: '2026-11-28T14:00:00Z', startedAt: null, endedAt: '2026-11-28T14:02:00Z', exceptionMessage: null, ...over };
}

/** The saved blobs, captured through the object URL the download makes. */
const saved: Blob[] = [];

beforeEach(() => {
  saved.length = 0;
  vi.spyOn(URL, 'createObjectURL').mockImplementation((b) => {
    saved.push(b as Blob);
    return 'blob:x';
  });
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
});

afterEach(() => vi.restoreAllMocks());

/** Renders the panel over a fake client. */
function renderPanel(client: FakeQueueClient) {
  render(
    <MemoryRouter initialEntries={['/runs?tab=queues&projectId=p1']}>
      <AuthContextTestHarness session={null} permissions={[PERMISSIONS.queuesManage]}>
        <ClientProvider clients={{ queueClient: client }}>
          <QueueItemsPanel queueId="q1" />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

/** A fake client serving the three items of the mockup. */
function mockupClient(): FakeQueueClient {
  return new FakeQueueClient([], {
    page: 0,
    pageSize: 25,
    totalCount: 3,
    items: [
      item({ itemId: 'a', reference: 'INV-10421', batchId: 'March invoices', addedByRunId: RUN_A, addedBy: { runId: RUN_A, source: 'workflow' }, output: { outcome: 'Successful', result: { entryNumber: '4711', readBack: true } } }),
      item({ itemId: 'b', reference: 'INV-10422', statusName: 'Failed', batchId: 'March invoices', category: 'Business', reasonCode: 'NO_PO', errorMessage: 'Invoice has no PO number', addedBy: { runId: null, source: 'console' } }),
      item({ itemId: 'c', reference: 'INV-10423', statusName: 'InProgress', batchId: 'March invoices', addedBy: { runId: null, source: 'email' } }),
    ],
  });
}

describe('Runs > Work queues list', () => {
  it('shows the columns, the run link with the workflow badge, the result summary and a failure category with its reason code', async () => {
    renderPanel(mockupClient());
    await screen.findByText('INV-10421');
    expect(screen.getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Reference', 'Status', 'Batch', 'Added by', 'Result', 'Updated', 'Actions']);
    const first = screen.getByTestId('item-row-a');
    expect(within(first).getByText('March invoices')).toBeInTheDocument();
    expect(within(first).getByRole('link', { name: /Open the run that added INV-10421/ }).getAttribute('href')).toBe(`/runs/${RUN_A}?projectId=p1`);
    expect(within(first).getByText('Added by a workflow')).toBeInTheDocument();
    expect(screen.getByTestId('item-result-a')).toHaveTextContent('entryNumber: 4711 · readBack: true');
    const failed = screen.getByTestId('item-result-b');
    expect(within(failed).getByTestId('category-Business')).toBeInTheDocument();
    expect(failed).toHaveTextContent('NO_PO');
    expect(screen.getByTestId('item-added-by-b')).toHaveTextContent('Added in the Console');
    expect(screen.getByTestId('item-added-by-c')).toHaveTextContent('Added from an email');
  });

  it('sends the Status, Batch and Category filters to the client and returns to the first page', async () => {
    const client = mockupClient();
    renderPanel(client);
    await screen.findByText('INV-10421');
    fireEvent.change(screen.getByLabelText('Category'), { target: { value: 'Business' } });
    await waitFor(() => expect(client.argsOf('listItems').at(-1)?.[4]).toEqual({ batchId: null, category: 'Business' }));
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Failed' } });
    const batch = screen.getByLabelText('Batch');
    fireEvent.change(batch, { target: { value: 'March invoices' } });
    fireEvent.blur(batch);
    await waitFor(() => expect(client.argsOf('listItems').at(-1)).toEqual(['q1', 0, 25, 'Failed', { batchId: 'March invoices', category: 'Business' }]));
  });

  it('shows the result-state messages as the Result cell for an item with no stored result', async () => {
    const client = new FakeQueueClient([], {
      page: 0, pageSize: 25, totalCount: 3,
      items: [
        item({ itemId: 'n', reference: 'none', output: { outcome: 'Successful' } }),
        item({ itemId: 'l', reference: 'big', output: { outcome: 'Successful', resultError: 'RESULT_TOO_LARGE' } }),
        item({ itemId: 'x', reference: 'bad', output: { outcome: 'Successful', resultError: 'RESULT_INVALID' } }),
      ],
    });
    renderPanel(client);
    await screen.findByText('none');
    expect(screen.getByTestId('item-result-n')).toHaveTextContent('No result saved');
    expect(screen.getByTestId('item-result-l')).toHaveTextContent('Result too large to store');
    expect(screen.getByTestId('item-result-x')).toHaveTextContent('Result could not be stored');
  });

  it('draws result values as plain text, never HTML', async () => {
    const client = new FakeQueueClient([], { page: 0, pageSize: 25, totalCount: 1, items: [item({ output: { result: { note: '<img src=x onerror=alert(1)>' } } })] });
    renderPanel(client);
    const cell = await screen.findByTestId('item-result-i1');
    expect(cell.querySelector('img')).toBeNull();
    expect(cell.textContent).toContain('<img src=x onerror=alert(1)>');
  });
});

/** The item detail of the mockup's INV-10421: two attempts, a result, reporting fields and input metadata. */
function detail(): Detail {
  return {
    item: item({
      itemId: 'a',
      reference: 'INV-10421',
      batchId: 'March invoices',
      lastRunId: RUN_B,
      addedBy: { runId: RUN_A, source: 'workflow' },
      inputMetadata: { v: 1, source: 'workflow', runId: RUN_A, workflowVersionId: 'v3-id', step: 'Add invoices', batch: 'March invoices', row: 12, addedAt: '2026-11-28T14:00:12Z', fields: { vendor: 'Acme Industrial Supply', amount: 1250 } },
      attemptsSummary: { attempts: 2, waitSeconds: 100, handlingSeconds: 145, neededPerson: true },
      output: { v: 1, outcome: 'Successful', result: { entryNumber: '4711', readBack: true }, fields: { exceptionType: 'price' } },
    }),
    attempts: {
      summary: { attempts: 2, waitSeconds: 100, handlingSeconds: 145, neededPerson: true },
      attempts: [
        { n: 1, runId: RUN_C, claimedAt: '2026-11-28T14:01:52Z', endedAt: '2026-11-28T14:02:12Z', outcome: 'Failed', category: 'System', reasonCode: 'ERP_UNREACHABLE', errorMessage: 'The ERP could not be reached.', lastStep: 'post_entry' },
        { n: 2, runId: RUN_B, claimedAt: '2026-11-28T14:02:30Z', endedAt: '2026-11-28T14:04:35Z', outcome: 'Successful', lastStep: 'end_success', approvals: { count: 1, waitSeconds: 360 } },
      ],
    },
  };
}

describe('Work queue item detail', () => {
  /** Opens the detail of the first item. */
  async function open(client: FakeQueueClient) {
    renderPanel(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Show details of INV-10421' }));
    return screen.findByTestId('item-detail');
  }

  it('shows what the platform recorded, the input metadata, the attempts table and the output', async () => {
    const client = mockupClient();
    client.detail = detail();
    const view = await open(client);
    expect(client.argsOf('getItem')[0]).toEqual(['q1', 'a']);
    expect(within(view).getByTestId('item-added')).toHaveTextContent('Added by a workflow');
    expect(within(view).getByTestId('item-added')).toHaveTextContent('step “Add invoices”');
    expect(within(view).getByTestId('item-added')).toHaveTextContent('row 12');
    expect(within(view).getByTestId('item-waited')).toHaveTextContent('1 min 40 s before it was picked up');
    expect(within(view).getByTestId('item-handled')).toHaveTextContent('2 min 25 s');
    expect(within(view).getByTestId('item-attempt-count')).toHaveTextContent('2');
    expect(within(view).getByTestId('item-outcome')).toHaveTextContent('needed a person: yes');
    expect(within(view).getByTestId('item-last-step')).toHaveTextContent('end_success');
    expect(within(view).getByTestId('item-input-fields')).toHaveTextContent('vendorAcme Industrial Supply');
    const attempts = within(within(view).getByTestId('item-attempts')).getAllByRole('row');
    expect(attempts).toHaveLength(3);
    expect(attempts[1]).toHaveTextContent('System error');
    expect(attempts[1]).toHaveTextContent('ERP_UNREACHABLE');
    expect(attempts[1]).toHaveTextContent('20 s');
    expect(attempts[2]).toHaveTextContent('Successful');
    expect(within(attempts[2]).getByRole('link').getAttribute('href')).toBe(`/runs/${RUN_B}?projectId=p1`);
    expect(within(view).getByTestId('item-output-result')).toHaveTextContent('entryNumber4711');
    expect(within(view).getByTestId('item-output-fields')).toHaveTextContent('exceptionTypeprice');
  });

  it('shows a failed item with its category, reason code and last error instead of a result', async () => {
    const client = mockupClient();
    const d = detail();
    d.item = { ...d.item, statusName: 'Failed', category: 'Business', reasonCode: 'NO_PO', errorMessage: 'Invoice has no PO number', output: { outcome: 'Failed', fields: { exceptionType: 'no PO' } } };
    client.detail = d;
    const view = await open(client);
    const failure = within(view).getByTestId('item-failure-detail');
    expect(failure).toHaveTextContent('Business');
    expect(failure).toHaveTextContent('NO_PO');
    expect(failure).toHaveTextContent('Invoice has no PO number');
    expect(within(view).getByText('Failed items show the last error instead of a result.')).toBeInTheDocument();
  });

  it('says why there is no result for the three result states', async () => {
    for (const [error, message] of [[undefined, 'No result saved: the performer’s End step has no result fields.'], ['RESULT_TOO_LARGE', 'Result too large to store: over 16 KB.'], ['RESULT_INVALID', 'Result could not be stored: not a set of named fields.']] as const) {
      const client = mockupClient();
      const d = detail();
      d.item = { ...d.item, result: null, output: { outcome: 'Successful', resultError: error } };
      client.detail = d;
      const view = await open(client);
      expect(within(view).getByTestId('item-result-state')).toHaveTextContent(message);
      cleanup();
    }
  });

  it('copies the output JSON and shows Copied', async () => {
    const writeText = vi.fn(async (_text: string) => undefined);
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
    const client = mockupClient();
    client.detail = detail();
    const view = await open(client);
    fireEvent.click(within(view).getByRole('button', { name: 'Copy JSON' }));
    await waitFor(() => expect(within(view).getByRole('status')).toHaveTextContent('Copied'));
    expect(JSON.parse(writeText.mock.calls[0][0])).toEqual({ result: { entryNumber: '4711', readBack: true }, fields: { exceptionType: 'price' } });
  });

  it('points an email item at the email view on the run page and draws values as plain text', async () => {
    const client = mockupClient();
    const d = detail();
    d.item = { ...d.item, inputMetadata: { source: 'email', fields: { subject: '<b>bold</b>' } }, addedBy: { runId: null, source: 'email' } };
    client.detail = d;
    const view = await open(client);
    expect(within(view).getByTestId('item-email-note')).toHaveTextContent('email view');
    expect(view.querySelector('b')).toBeNull();
    expect(within(view).getByTestId('item-input-fields')).toHaveTextContent('<b>bold</b>');
  });

  it('shows the Content card before Input metadata, nested values as formatted JSON text, never as markup', async () => {
    const client = mockupClient();
    const d = detail();
    d.content = { vendor: 'Acme', note: '<img src=x onerror=alert(1)>', lines: [{ sku: 'A1', qty: 2 }] };
    client.detail = d;
    const view = await open(client);
    const content = within(view).getByTestId('item-content');
    expect(content).toHaveTextContent('vendorAcme');
    expect(content).toHaveTextContent('<img src=x onerror=alert(1)>');
    expect(content.querySelector('img')).toBeNull();
    expect(content.textContent).toContain(JSON.stringify([{ sku: 'A1', qty: 2 }], null, 2));
    const headings = within(view).getAllByRole('heading', { level: 4 }).map((h) => h.textContent);
    expect(headings.indexOf('Content')).toBeGreaterThan(-1);
    expect(headings.indexOf('Content')).toBeLessThan(headings.indexOf('Input metadata'));
  });

  it('says so when an item has no stored content', async () => {
    const client = mockupClient();
    client.detail = { ...detail(), content: null };
    const view = await open(client);
    expect(within(view).getByTestId('item-content-none')).toHaveTextContent('no stored content');
    expect(within(view).queryByTestId('item-content')).toBeNull();
  });

  it('draws an email item from its content with the email view, in place of the note', async () => {
    const client = mockupClient();
    const d = detail();
    d.item = { ...d.item, inputMetadata: { source: 'email', fields: {} }, addedBy: { runId: null, source: 'email' } };
    d.content = { source: 'email', from: { address: 'ap@vendor.example', domain: 'vendor.example' }, subject: '<b>Invoice</b> 4711', bodyText: 'Please pay.', attachments: [], refusedAttachments: [] };
    client.detail = d;
    const view = await open(client);
    expect(within(view).queryByTestId('item-email-note')).toBeNull();
    expect(view).toHaveTextContent('ap@vendor.example');
    expect(view).toHaveTextContent('<b>Invoice</b> 4711');
    expect(view.querySelector('b')).toBeNull();
  });

  it('shows a plain message when the item cannot be loaded', async () => {
    const client = mockupClient();
    client.failOn.getItem = new ApiError('gone', 404, 'not-found');
    renderPanel(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Show details of INV-10421' }));
    expect((await screen.findByRole('alert')).textContent).toMatch(/no longer exists/);
  });
});

describe('Export CSV', () => {
  it('downloads with the current filters through the client', async () => {
    const client = mockupClient();
    renderPanel(client);
    await screen.findByText('INV-10421');
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Failed' } });
    fireEvent.change(screen.getByLabelText('Category'), { target: { value: 'System' } });
    fireEvent.click(screen.getByRole('button', { name: 'Export CSV' }));
    await waitFor(() => expect(client.argsOf('exportItems')).toHaveLength(1));
    expect(client.argsOf('exportItems')[0]).toEqual(['q1', 'Failed', { batchId: null, category: 'System' }]);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(screen.queryByTestId('export-truncated')).toBeNull();
    expect(screen.queryByTestId('export-error')).toBeNull();
  });

  it('shows the note when the export was cut at 10,000 items', async () => {
    const client = mockupClient();
    client.exportResult = { blob: new Blob(['x']), truncated: true };
    renderPanel(client);
    await screen.findByText('INV-10421');
    fireEvent.click(screen.getByRole('button', { name: 'Export CSV' }));
    expect(await screen.findByTestId('export-truncated')).toHaveTextContent('Only the first 10,000 items were exported.');
  });

  it('shows an error message when the export fails, and the button works again', async () => {
    const client = mockupClient();
    client.exportResult = new ApiError('Server error', 500, 'unknown');
    renderPanel(client);
    await screen.findByText('INV-10421');
    fireEvent.click(screen.getByRole('button', { name: 'Export CSV' }));
    expect(await screen.findByTestId('export-error')).toHaveTextContent('The export failed.');
    expect(screen.getByRole('button', { name: 'Export CSV' })).toBeEnabled();
    expect(saved).toHaveLength(0);
  });
});
