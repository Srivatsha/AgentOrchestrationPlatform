/**
 * File: connectionDataFixtures.tsx
 * Added 2026-11-27 (build-project-connections-b, B4). Test-only fixtures and a fake `IConnectionDataClient` for the Data tab, the query
 * editor and the add-tables dialog: four data items (a table, a view and an approved and a draft query), a finished query test, and one
 * factory with every method a `vi.fn`. Fake clients stand in for the interface, never the network. No secret or real data appears here.
 */
import { vi, type Mock } from 'vitest';
import type { DataItem, DataItemList, IConnectionDataClient, QueryCheckResult, QueryTestResult } from '@/shared/api/IConnectionDataClient';

/** A table item. */
export const TABLE_ITEM: DataItem = {
  key: 'read_orders',
  displayName: 'Read orders',
  description: 'Rows of dbo.orders',
  kind: 'table',
  schemaObject: 'dbo.orders',
  readsFrom: null,
  inputs: [],
  columns: [{ name: 'id', type: 'int', sensitive: false }],
  sql: null,
  status: 'approved',
};

/** A view item. */
export const VIEW_ITEM: DataItem = { ...TABLE_ITEM, key: 'read_v_open', displayName: 'Read v_open', kind: 'view', schemaObject: 'sales.v_open' };

/** An approved query item. */
export const APPROVED_QUERY: DataItem = {
  key: 'open_invoices',
  displayName: 'Open invoices',
  description: 'Invoices not yet paid for a vendor',
  kind: 'query',
  schemaObject: null,
  readsFrom: ['dbo.invoices'],
  inputs: [{ name: 'vendorId', type: 'integer', required: true, sensitive: false }],
  columns: [{ name: 'InvoiceId', type: 'int', sensitive: false }],
  sql: 'SELECT InvoiceId FROM dbo.invoices WHERE VendorId = @vendorId',
  status: 'approved',
};

/** A draft query item. */
export const DRAFT_QUERY: DataItem = { ...APPROVED_QUERY, key: 'late_invoices', displayName: 'Late invoices', status: 'draft' };

/** A removed-when-approved item. */
export const REMOVED_ITEM: DataItem = { ...TABLE_ITEM, key: 'read_old', displayName: 'Read old', schemaObject: 'dbo.old', status: 'removedWhenApproved' };

/** The four-item list of an editable, owned connection. */
export function dataList(over: Partial<DataItemList> = {}): DataItemList {
  return { items: [TABLE_ITEM, VIEW_ITEM, APPROVED_QUERY, DRAFT_QUERY], canEdit: true, owned: true, submission: null, ...over };
}

/** An accepted check. */
export const ACCEPTED_CHECK: QueryCheckResult = { accepted: true, code: null, position: null, message: null, inputsFound: ['vendorId'], readsFrom: ['dbo.invoices'] };

/** A finished, successful query test. */
export function queryTestResult(over: Partial<QueryTestResult> = {}): QueryTestResult {
  return {
    status: 'Completed',
    outcomeCode: 'OK',
    message: null,
    columns: [
      { name: 'InvoiceId', sqlType: 'int', readable: true },
      { name: 'Note', sqlType: 'nvarchar', readable: true },
    ],
    columnsTruncated: false,
    rows: [['1042', 'first']],
    rowCount: 1,
    truncated: false,
    cellsTruncated: false,
    elapsedMs: 12,
    writeRights: { checked: true, warnings: [], loginCanWrite: false },
    expired: false,
    ...over,
  };
}

/** A fake data client: every method a `vi.fn` with a sensible default answer. */
export function fakeDataClient(over: Partial<IConnectionDataClient> = {}): IConnectionDataClient & { [K in keyof IConnectionDataClient]: Mock } {
  const saved = { connectionId: 'c', revisionId: 'r', definitionVersionId: 'v', action: 'query-saved', keys: ['late_invoices'], itemCount: 4, saved: true, replacedKey: null };
  return {
    listDataItems: vi.fn().mockResolvedValue(dataList()),
    checkQuery: vi.fn().mockResolvedValue(ACCEPTED_CHECK),
    saveQuery: vi.fn().mockResolvedValue(saved),
    addTables: vi.fn().mockResolvedValue({ ...saved, action: 'items-added', keys: ['read_customers'] }),
    removeItem: vi.fn().mockResolvedValue({ ...saved, action: 'item-removed', keys: ['read_orders'] }),
    requestQueryTest: vi.fn().mockResolvedValue({ jobId: 'qt-1' }),
    getQueryTest: vi.fn().mockResolvedValue(queryTestResult()),
    ...over,
  } as IConnectionDataClient & { [K in keyof IConnectionDataClient]: Mock };
}
