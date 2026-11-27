/**
 * File: QueryEditor.test.tsx
 * Added 2026-11-27 (build-project-connections-b, B4). Tests of the query editor: the inputs found by the server's check fill the inputs
 * table (types in words); the Checks card ticks or crosses its four lines; Run test renders columns and rows as TEXT (a cell holding
 * markup stays text), shows "(not shown)" for an unreadable column, the writable-login line and plain errors; the approved-login line;
 * the D5 warning when editing an approved query; Save sends the declared inputs and columns and never a test value; and after a test
 * run and after the editor closes no test value or row is in local or session storage, and a reopened editor holds none.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import type { DataItem } from '@/shared/api/IConnectionDataClient';
import { renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { ACCEPTED_CHECK, APPROVED_QUERY, DRAFT_QUERY, fakeDataClient, queryTestResult } from '@/shared/test/connectionDataFixtures';
import { QueryEditor } from './QueryEditor';

const CONN = '11111111-0000-0000-0000-000000000001';
const SQL = 'SELECT InvoiceId, Note FROM dbo.invoices WHERE VendorId = @vendorId';
const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Renders the editor over a fake data client. */
function mount(data = fakeDataClient(), opts: { item?: DataItem | null; canTest?: boolean; onClose?(): void; onSaved?(m: string): void } = {}) {
  const onClose = opts.onClose ?? vi.fn();
  const onSaved = opts.onSaved ?? vi.fn();
  const view = renderFramework(<QueryEditor connectionId={CONN} item={opts.item ?? null} canTest={opts.canTest ?? true} pollMs={5} checkDelayMs={5} onClose={onClose} onSaved={onSaved} />, { codes: MANAGE, clients: { connectionDataClient: data } });
  return { data, onClose, onSaved, ...view };
}

/** Types the query and waits for the check to settle. */
async function typeQuery(sql = SQL) {
  fireEvent.change(screen.getByLabelText('Query'), { target: { value: sql } });
  await waitFor(() => expect(screen.queryByText('Checking...')).toBeNull());
  await screen.findByTestId('reads-from');
}

/** Fills the one required test value and starts the run. */
async function runTest(value = '1042') {
  fireEvent.change(await screen.findByLabelText('Test value for vendorId'), { target: { value } });
  fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
}

afterEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
});

describe('Query editor: inputs and checks', () => {
  it('fills the inputs table from the check, with types in words, and the reads-from list', async () => {
    const { data } = mount();
    await typeQuery();
    expect(data.checkQuery).toHaveBeenCalledWith(CONN, { sql: SQL });
    const inputs = screen.getByTestId('inputs-found');
    expect(within(inputs).getByText('@vendorId')).toBeInTheDocument();
    const type = within(inputs).getByLabelText('Type of vendorId');
    expect(within(type).getAllByRole('option').map((o) => o.textContent)).toEqual(['whole number', 'number', 'text', 'true or false', 'date', 'date and time', 'ID']);
    expect(within(screen.getByTestId('reads-from')).getByText('dbo.invoices')).toBeInTheDocument();
    expect(screen.getByTestId('no-secrets-note')).toHaveTextContent('Do not put passwords or other secrets in a query; approvers and developers can read it.');
  });

  it('ticks all four check lines for an accepted query', async () => {
    mount();
    await typeQuery();
    const card = screen.getByTestId('checks-card');
    for (const id of ['read', 'inputs', 'tables', 'comments']) expect(card.querySelector(`[data-check="${id}"]`)).toHaveAttribute('data-state', 'pass');
  });

  it('crosses the comments line for COMMENT_NOT_ALLOWED and the read line for QUERY_NOT_READ_ONLY, with plain words', async () => {
    const data = fakeDataClient({ checkQuery: vi.fn().mockResolvedValue({ accepted: false, code: 'COMMENT_NOT_ALLOWED', position: 4, message: 'x', inputsFound: [], readsFrom: [] }) });
    mount(data);
    fireEvent.change(screen.getByLabelText('Query'), { target: { value: '-- hi' } });
    expect(await screen.findByTestId('check-message')).toHaveTextContent('Comments are not allowed in a query');
    const card = screen.getByTestId('checks-card');
    expect(card.querySelector('[data-check="comments"]')).toHaveAttribute('data-state', 'fail');
    expect(card.querySelector('[data-check="read"]')).toHaveAttribute('data-state', 'unknown');
    data.checkQuery.mockResolvedValue({ accepted: false, code: 'QUERY_NOT_READ_ONLY', position: null, message: 'x', inputsFound: [], readsFrom: [] });
    fireEvent.change(screen.getByLabelText('Query'), { target: { value: 'DELETE FROM dbo.x' } });
    await waitFor(() => expect(card.querySelector('[data-check="read"]')).toHaveAttribute('data-state', 'fail'));
    expect(screen.getByRole('button', { name: 'Save to the draft' })).toBeDisabled();
  });

  it('says so when checking is rate limited', async () => {
    mount(fakeDataClient({ checkQuery: vi.fn().mockRejectedValue(new ApiError('x', 429, 'unknown', 'CHECK_RATE_LIMITED')) }));
    fireEvent.change(screen.getByLabelText('Query'), { target: { value: SQL } });
    expect(await screen.findByText(/Checking is paused for a moment/)).toBeInTheDocument();
  });

  it('warns inline when a test value does not fit a whole number, and does not run', async () => {
    mount();
    await typeQuery();
    fireEvent.change(screen.getByLabelText('Type of vendorId'), { target: { value: 'integer' } });
    fireEvent.change(screen.getByLabelText('Test value for vendorId'), { target: { value: '1,042' } });
    expect(screen.getByText('This is not a whole number.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Run test' })).toBeDisabled();
  });
});

describe('Query editor: test run', () => {
  it('shows the approved-login line, then rows as text with the row and time summary', async () => {
    const { data } = mount(fakeDataClient({ getQueryTest: vi.fn().mockResolvedValue(queryTestResult({ rows: [['<img src=x onerror=alert(1)>', 'second']] })) }));
    expect(screen.getByTestId('tested-with-line')).toHaveTextContent("Tested with this connection's approved login.");
    await typeQuery();
    await runTest();
    expect(await screen.findByTestId('query-test-summary')).toHaveTextContent('Test result: 1 row in 12 ms');
    expect(data.requestQueryTest).toHaveBeenCalledWith(CONN, expect.objectContaining({ sql: SQL, sampleValues: { vendorId: '1042' } }));
    const result = screen.getByTestId('query-test-result');
    expect(within(result).getByText('<img src=x onerror=alert(1)>')).toBeInTheDocument();
    expect(result.querySelector('img')).toBeNull();
    expect(screen.queryByTestId('writable-login-line')).toBeNull();
  });

  it('shows (not shown) for an unreadable column and fills the output columns from the test', async () => {
    const result = queryTestResult({ columns: [{ name: 'InvoiceId', sqlType: 'int', readable: true }, { name: 'Blob', sqlType: 'varbinary', readable: false }], rows: [['7']] });
    mount(fakeDataClient({ getQueryTest: vi.fn().mockResolvedValue(result) }));
    await typeQuery();
    await runTest();
    const table = await screen.findByRole('table', { name: 'Test rows' });
    expect(within(table).getByText('(not shown)')).toBeInTheDocument();
    const outputs = screen.getByTestId('output-columns');
    await waitFor(() => expect(within(outputs).getByLabelText('Name of output column 1')).toHaveValue('InvoiceId'));
    expect(within(outputs).queryByDisplayValue('Blob')).toBeNull();
  });

  it('shows the writable-login line when the test says the login can write', async () => {
    mount(fakeDataClient({ getQueryTest: vi.fn().mockResolvedValue(queryTestResult({ writeRights: { checked: true, warnings: ['LOGIN_CAN_WRITE'], loginCanWrite: true } })) }));
    await typeQuery();
    await runTest();
    expect(await screen.findByTestId('writable-login-line')).toHaveTextContent('This login can write. Queries are still read-only, but ask for a read-only login.');
  });

  it('words refusals: not approved yet, rate limit, and the server message of a failed test', async () => {
    const data = fakeDataClient({ requestQueryTest: vi.fn().mockRejectedValue(new ApiError('x', 409, 'already-resolved', 'CONNECTION_NOT_ACTIVE')) });
    mount(data);
    await typeQuery();
    await runTest();
    expect(await screen.findByText('Query tests run after the connection is approved.', { selector: 'div,p,span' })).toBeInTheDocument();
    data.requestQueryTest.mockRejectedValue(new ApiError('x', 429, 'unknown', 'QUERY_TEST_RATE_LIMITED'));
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText('Too many query tests just now. Wait a while and try again.')).toBeInTheDocument();
    data.requestQueryTest.mockResolvedValue({ jobId: 'qt-2' });
    data.getQueryTest.mockResolvedValue(queryTestResult({ status: 'Failed', outcomeCode: 'DB_OBJECT_NOT_FOUND', message: 'fixed', rows: [], columns: [] }));
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText('A table, view or column in the query does not exist, or this login cannot read it.')).toBeInTheDocument();
  });

  it('cannot run before the connection is approved', async () => {
    mount(fakeDataClient(), { canTest: false });
    await typeQuery();
    expect(screen.getByTestId('test-after-approval')).toHaveTextContent('Query tests run after the connection is approved.');
    expect(screen.getByRole('button', { name: 'Run test' })).toBeDisabled();
  });

  it('keeps no test value or row in local or session storage, and holds none after closing and reopening', async () => {
    const setLocal = vi.spyOn(Storage.prototype, 'setItem');
    const first = mount(fakeDataClient({ getQueryTest: vi.fn().mockResolvedValue(queryTestResult({ rows: [['CANARY-ROW', 'x']] })) }));
    await typeQuery();
    await runTest('987654');
    await screen.findByTestId('query-test-summary');
    const dump = JSON.stringify({ ...window.localStorage }) + JSON.stringify({ ...window.sessionStorage });
    expect(dump).not.toContain('987654');
    expect(dump).not.toContain('CANARY-ROW');
    for (const call of setLocal.mock.calls) expect(String(call[1])).not.toMatch(/987654|CANARY-ROW/);
    first.unmount();
    mount();
    await typeQuery();
    expect(screen.getByLabelText('Test value for vendorId')).toHaveValue('');
    expect(screen.queryByTestId('query-test-result')).toBeNull();
    expect(document.body.textContent).not.toContain('CANARY-ROW');
    setLocal.mockRestore();
  });
});

describe('Query editor: save', () => {
  it('shows the new-version warning when editing an approved query, and not for a draft one', async () => {
    const first = mount(fakeDataClient(), { item: APPROVED_QUERY });
    expect(screen.getByTestId('new-version-warning')).toHaveTextContent('Saving makes a new version of this query. Projects that picked the old one need a link change, and tools must be regenerated.');
    first.unmount();
    mount(fakeDataClient(), { item: DRAFT_QUERY });
    expect(screen.queryByTestId('new-version-warning')).toBeNull();
  });

  it('saves the query with its inputs and columns, and no test value', async () => {
    const { data, onSaved } = mount();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Open invoices' } });
    fireEvent.change(screen.getByLabelText('What it returns (for agents)'), { target: { value: 'Unpaid invoices' } });
    await typeQuery();
    fireEvent.change(screen.getByLabelText('Test value for vendorId'), { target: { value: '555' } });
    fireEvent.change(screen.getByLabelText('Type of vendorId'), { target: { value: 'integer' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add an output column' }));
    fireEvent.change(screen.getByLabelText('Name of output column 1'), { target: { value: 'InvoiceId' } });
    fireEvent.click(screen.getByLabelText('InvoiceId is sensitive'));
    fireEvent.click(screen.getByRole('button', { name: 'Save to the draft' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalled());
    const body = data.saveQuery.mock.calls[0][1];
    expect(body).toEqual({
      displayName: 'Open invoices',
      description: 'Unpaid invoices',
      sql: SQL,
      parameters: [{ name: 'vendorId', type: 'integer', required: true }],
      columns: [{ name: 'InvoiceId', type: 'nvarchar', sensitive: true }],
    });
    expect(JSON.stringify(body)).not.toContain('555');
  });

  it('sends the key when editing and words a reused name', async () => {
    const data = fakeDataClient({ saveQuery: vi.fn().mockRejectedValue(new ApiError('x', 400, 'validation', 'OPERATION_KEY_REUSED')) });
    mount(data, { item: DRAFT_QUERY });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Save to the draft' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Save to the draft' }));
    expect(await screen.findByTestId('save-failure')).toHaveTextContent('Give this query another name');
    expect(data.saveQuery.mock.calls[0][1]).toMatchObject({ key: 'late_invoices' });
  });

  it('closes on Cancel without saving', async () => {
    const { data, onClose } = mount(fakeDataClient({ checkQuery: vi.fn().mockResolvedValue(ACCEPTED_CHECK) }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onClose).toHaveBeenCalled();
    expect(data.saveQuery).not.toHaveBeenCalled();
  });
});
