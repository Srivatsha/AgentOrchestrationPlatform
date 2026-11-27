/**
 * File: ApprovalPanel.data.test.tsx
 * Added 2026-11-27 (build-project-connections-b, B4). Tests of the approver's view of a relational submission with data changes: the plain
 * list of added, changed and removed items; each query's name, description, full SQL (as read-only text), inputs, output columns, reads-from and
 * "Test-run: yes, <when>" or "Not test-run"; a table that gains columns (with the link count); a removed row's pinned tools; the blocked
 * message with Approve disabled and no tick box; and the plain wording of a 409 WRITABLE_LOGIN_NOT_ALLOWED and a 400 OPERATION_KEY_REUSED.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import type { OperationDiff } from '@/shared/api/IConnectionWizardClient';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ApprovalPanel } from './ApprovalPanel';

const SQL = 'SELECT InvoiceId FROM dbo.invoices WHERE VendorId = @vendorId';

const OPERATIONS: OperationDiff[] = [
  {
    key: 'open_invoices',
    method: '',
    path: '',
    change: 'added',
    kind: 'approvedQuery',
    kindLabel: 'Query',
    displayName: 'Open invoices',
    description: 'Unpaid invoices of a vendor',
    sql: SQL,
    readsFrom: ['dbo.invoices'],
    parameters: [{ name: 'vendorId', type: 'integer', required: true }],
    columns: [{ name: 'InvoiceId', type: 'int' }],
    testedAt: '2026-11-27T09:00:00Z',
  },
  { key: 'late_invoices', method: '', path: '', change: 'added', kind: 'approvedQuery', kindLabel: 'Query', displayName: 'Late invoices', description: '', sql: '<b>SELECT 1</b>', readsFrom: [], parameters: [], columns: [], testedAt: null },
  { key: 'read_orders', method: '', path: '', change: 'changed', kind: 'readTable', kindLabel: 'Table', displayName: 'Read orders', schemaObject: 'dbo.orders', columnsAdded: { columns: ['Region', 'Margin'], linkCount: 3 } },
  { key: 'read_old', method: '', path: '', change: 'removed', kind: 'readTable', kindLabel: 'Table', displayName: 'Read old', schemaObject: 'dbo.old', pinnedTools: [{ name: 'orders_old', version: 2 }] },
  { key: 'read_same', method: '', path: '', change: 'unchanged', kind: 'readTable', kindLabel: 'Table', displayName: 'Same one' },
];

/** Mounts the panel with the given view parts and wizard client. */
function mount(over: Parameters<typeof submissionView>[0] = {}, wizard?: ReturnType<typeof fakeWizardClient>) {
  const view = submissionView({
    definition: { kind: 'changed', authBefore: null, authAfter: null, operations: OPERATIONS, manifestJson: '{}' },
    approval: { canApprove: true, reasonCode: 'CAN_APPROVE', reason: '', eligibleApprovers: [], noEligibleApprover: false },
    ...over,
  });
  const client = wizard ?? fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(view) });
  renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.connectorsPublish], clients: { connectionWizardClient: client } });
  return client;
}

describe('ApprovalPanel data changes', () => {
  it('lists added, changed and removed items and leaves unchanged ones out', async () => {
    mount();
    const list = await screen.findByTestId('data-changes');
    expect(within(list).getByTestId('data-change-open_invoices')).toHaveAttribute('data-change', 'added');
    expect(within(list).getByTestId('data-change-read_orders')).toHaveAttribute('data-change', 'changed');
    expect(within(list).getByTestId('data-change-read_old')).toHaveAttribute('data-change', 'removed');
    expect(within(list).queryByText('Same one')).toBeNull();
    expect(screen.queryByRole('table', { name: 'Operations of the generated definition' })).toBeNull();
    expect(screen.getByText('Show the whole generated definition')).toBeInTheDocument();
  });

  it('shows a query in full: SQL as text, inputs, output columns, reads-from and whether it was test-run', async () => {
    mount();
    const query = within(await screen.findByTestId('data-change-open_invoices'));
    expect(query.getByText('Open invoices')).toBeInTheDocument();
    expect(query.getByText('Unpaid invoices of a vendor')).toBeInTheDocument();
    expect(query.getByTestId('sql-open_invoices')).toHaveTextContent(SQL);
    expect(query.getByText('@vendorId: whole number, required')).toBeInTheDocument();
    expect(query.getByText('InvoiceId (int)')).toBeInTheDocument();
    expect(query.getByText('dbo.invoices')).toBeInTheDocument();
    expect(query.getByTestId('tested-open_invoices')).toHaveTextContent(/^Test-run: yes, /);
    expect(within(screen.getByTestId('data-change-late_invoices')).getByTestId('tested-late_invoices')).toHaveTextContent('Not test-run');
  });

  it('renders SQL as text, never as markup', async () => {
    mount();
    const sql = await screen.findByTestId('sql-late_invoices');
    expect(sql).toHaveTextContent('<b>SELECT 1</b>');
    expect(sql.querySelector('b')).toBeNull();
  });

  it('says which columns a table gains and how many links picked it, and lists the pinned tools of a removed row', async () => {
    mount();
    expect(await screen.findByTestId('columns-added')).toHaveTextContent('Adds columns Region, Margin to Read orders, which 3 project links picked.');
    expect(screen.getByTestId('removed-read_old')).toHaveTextContent('orders_old (version 2)');
    expect(screen.getByTestId('removed-read_old')).toHaveTextContent('archive the tool or change the links to stop it');
  });

  it('shows the blocked message and disables Approve, with no tick box', async () => {
    mount({ queryApprovalBlocked: true, queryApprovalBlockedCode: 'WRITABLE_LOGIN_NOT_ALLOWED', queryApprovalBlockedMessage: "This connection's login can change data. Ask your DBA for a read-only login, then check the login again." });
    const blocked = await screen.findByTestId('query-approval-blocked');
    expect(blocked).toHaveTextContent("This connection's login can change data. Ask your DBA for a read-only login, then check the login again.");
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
    expect(screen.queryByRole('checkbox')).toBeNull();
  });

  it('keeps Approve enabled when nothing blocks it', async () => {
    mount({ queryApprovalBlocked: false });
    await screen.findByTestId('data-changes');
    expect(screen.queryByTestId('query-approval-blocked')).toBeNull();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled();
  });

  it('words a 409 WRITABLE_LOGIN_NOT_ALLOWED and a 400 OPERATION_KEY_REUSED', async () => {
    const wizard = fakeWizardClient({
      getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ definition: { kind: 'changed', authBefore: null, authAfter: null, operations: OPERATIONS, manifestJson: '{}' }, approval: { canApprove: true, reasonCode: 'CAN_APPROVE', reason: '', eligibleApprovers: [], noEligibleApprover: false } })),
      approve: vi.fn().mockRejectedValueOnce(new ApiError('x', 409, 'already-resolved', 'WRITABLE_LOGIN_NOT_ALLOWED')).mockRejectedValueOnce(new ApiError('x', 400, 'validation', 'OPERATION_KEY_REUSED')),
    });
    mount({}, wizard);
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText("This connection's login can change data. Ask your DBA for a read-only login, then check the login again.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Approve' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(screen.getByText(/used before for something different/)).toBeInTheDocument());
  });
});
