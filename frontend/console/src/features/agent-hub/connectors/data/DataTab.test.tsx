/**
 * File: DataTab.test.tsx
 * Added 2026-11-27 (build-project-connections-b, B4). Tests of the Data tab: rows with kinds, reads-from, inputs and statuses; the
 * "Removed when approved" tooltip; the footer sentence; read-only for a caller who cannot edit and for a legacy (not owned) connection;
 * Add tables or views (Discover, kind labels, items already present marked and disabled, the ticked keys sent); Remove with a
 * confirmation; Make a tool; Edit opening the query editor.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import { CONNECTION, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { SQL_CARD, fakeWizardClient, relationalJob } from '@/shared/test/connectionWizardFixtures';
import { REMOVED_ITEM, dataList, fakeDataClient } from '@/shared/test/connectionDataFixtures';
import { DATA_FOOTER, DataTab, useDataItems } from './DataTab';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const SQL_CONNECTION = { ...CONNECTION, typeKey: 'sql-server', definitionOwned: true, name: 'Orders DB' };

/** Mounts the tab with the loader the page uses. */
function Harness({ approved = true, onMakeTool = vi.fn(), onChanged = vi.fn() }: { approved?: boolean; onMakeTool?(k: string): void; onChanged?(m: string): void }) {
  const load = useDataItems(SQL_CONNECTION.connectionId, true);
  return <DataTab connection={SQL_CONNECTION} load={load} approved={approved} onMakeTool={onMakeTool} onChanged={onChanged} pollMs={5} checkDelayMs={5} />;
}

/** Renders the harness with a fake data client. */
function mount(data = fakeDataClient(), over: { codes?: readonly string[]; approved?: boolean; onMakeTool?(k: string): void; onChanged?(m: string): void; wizard?: ReturnType<typeof fakeWizardClient> } = {}) {
  const wizard = over.wizard ?? fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]) });
  renderFramework(<Harness approved={over.approved} onMakeTool={over.onMakeTool} onChanged={over.onChanged} />, { codes: over.codes ?? MANAGE, clients: { connectionDataClient: data, connectionWizardClient: wizard } });
  return { data, wizard };
}

describe('Data tab', () => {
  it('lists items with their kind, what they read, their inputs and their status', async () => {
    mount();
    const table = await screen.findByRole('table', { name: 'Data items' });
    const orders = within(within(table).getByTestId('data-row-read_orders'));
    expect(orders.getByText('Table')).toBeInTheDocument();
    expect(orders.getByText('dbo.orders')).toBeInTheDocument();
    expect(within(within(table).getByTestId('data-row-read_v_open')).getByText('View')).toBeInTheDocument();
    const query = within(within(table).getByTestId('data-row-open_invoices'));
    expect(query.getByText('Query')).toBeInTheDocument();
    expect(query.getByText('dbo.invoices')).toBeInTheDocument();
    expect(query.getByText('@vendorId (whole number)')).toBeInTheDocument();
    expect(query.getByText('Approved')).toBeInTheDocument();
    expect(within(within(table).getByTestId('data-row-late_invoices')).getByText('Draft')).toBeInTheDocument();
    expect(screen.getByTestId('data-footer')).toHaveTextContent(DATA_FOOTER);
  });

  it('shows Waiting for approval and Removed when approved with the pinned-tools tooltip', async () => {
    const data = fakeDataClient({ listDataItems: vi.fn().mockResolvedValue(dataList({ items: [{ ...REMOVED_ITEM }, { ...REMOVED_ITEM, key: 'w', displayName: 'Waiting one', status: 'waitingForApproval' }] })) });
    mount(data);
    const removed = await screen.findByText('Removed when approved');
    expect(removed).toHaveAttribute('title', 'Tools pinned to an earlier version keep running it; archive the tool or change the links to stop it.');
    expect(screen.getByText('Waiting for approval')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove Read old' })).toBeNull();
  });

  it('is read-only when the caller cannot edit', async () => {
    mount(fakeDataClient({ listDataItems: vi.fn().mockResolvedValue(dataList({ canEdit: false })) }), { codes: [PERMISSIONS.agentsView] });
    await screen.findByRole('table', { name: 'Data items' });
    expect(screen.queryByRole('button', { name: '+ Write a query' })).toBeNull();
    expect(screen.queryByRole('button', { name: '+ Add tables or views' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Remove Read orders' })).toBeNull();
    expect(screen.getByText(/needs permission to manage connectors/)).toBeInTheDocument();
  });

  it('is read-only for a legacy connection, with the link to the definition screen', async () => {
    mount(fakeDataClient({ listDataItems: vi.fn().mockResolvedValue(dataList({ owned: false })) }));
    await screen.findByRole('table', { name: 'Data items' });
    expect(screen.queryByRole('button', { name: '+ Write a query' })).toBeNull();
    expect(screen.getByText(/uses a shared definition/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open the definition screen' })).toBeInTheDocument();
  });

  it('adds the ticked tables from a Discover, marking items already present', async () => {
    const wizard = fakeWizardClient({
      listTypes: vi.fn().mockResolvedValue([SQL_CARD]),
      requestRelationalJob: vi.fn().mockResolvedValue(relationalJob({ kind: 'Introspection', status: 'Pending', outcomeCode: null })),
      getRelationalJob: vi.fn().mockResolvedValue(
        relationalJob({
          kind: 'Introspection',
          items: [
            { key: 'read_orders', displayName: 'Read orders', schema: 'dbo', object: 'orders', columnCount: 3, description: '', objectKind: 'table' },
            { key: 'read_customers', displayName: 'Read customers', schema: 'dbo', object: 'customers', columnCount: 5, description: '', objectKind: 'indexedView' },
          ],
        }),
      ),
    });
    const onChanged = vi.fn();
    const { data } = mount(fakeDataClient(), { wizard, onChanged });
    fireEvent.click(await screen.findByRole('button', { name: '+ Add tables or views' }));
    fireEvent.click(screen.getByRole('button', { name: 'Discover tables and views' }));
    const list = await screen.findByTestId('add-tables-list');
    expect(within(list).getByText('(already added)')).toBeInTheDocument();
    expect(within(list).getByLabelText('Add dbo.orders')).toBeDisabled();
    expect(within(list).getByText('Indexed view')).toBeInTheDocument();
    fireEvent.click(within(list).getByLabelText('Add dbo.customers'));
    fireEvent.click(screen.getByRole('button', { name: 'Add 1' }));
    await waitFor(() => expect(data.addTables).toHaveBeenCalledWith(SQL_CONNECTION.connectionId, { jobId: expect.any(String), keys: ['read_customers'] }));
    await waitFor(() => expect(onChanged).toHaveBeenCalled());
  });

  it('asks before removing, then removes from the draft', async () => {
    const onChanged = vi.fn();
    const { data } = mount(fakeDataClient(), { onChanged });
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Read orders' }));
    expect(data.removeItem).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(data.removeItem).toHaveBeenCalledWith(SQL_CONNECTION.connectionId, 'read_orders'));
    await waitFor(() => expect(onChanged).toHaveBeenCalled());
  });

  it('words a refused removal', async () => {
    const data = fakeDataClient({ removeItem: vi.fn().mockRejectedValue(new ApiError('x', 400, 'validation', 'DATA_ITEM_REQUIRED')) });
    mount(data);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Read orders' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }));
    expect(await screen.findByTestId('data-failure')).toHaveTextContent('The last table or view cannot be removed');
  });

  it('offers Make a tool on approved rows only, and reports the key', async () => {
    const onMakeTool = vi.fn();
    mount(fakeDataClient(), { onMakeTool });
    await screen.findByRole('table', { name: 'Data items' });
    expect(screen.queryByRole('button', { name: 'Make a tool from Late invoices' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Make a tool from Open invoices' }));
    expect(onMakeTool).toHaveBeenCalledWith('open_invoices');
  });

  it('opens the query editor on Edit and from Write a query', async () => {
    mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Late invoices' }));
    expect(await screen.findByTestId('query-editor')).toBeInTheDocument();
    expect(screen.getByLabelText('Name')).toHaveValue('Late invoices');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    fireEvent.click(await screen.findByRole('button', { name: '+ Write a query' }));
    expect(await screen.findByLabelText('Name')).toHaveValue('');
  });
});
