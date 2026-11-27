/**
 * File: IConnectionDataClient.ts
 * Added 2026-11-27 (build-project-connections-b, B4). The Console's contract for a relational connection's Data tab: the items
 * (tables, views, indexed views and queries) with their status, the pure query check, saving and removing items, adding discovered
 * tables, and the query test run. Shapes mirror the Platform API's camelCase JSON (`ConnectionDataService`). Query text, test values
 * and result rows travel only in request and response bodies: they are never put in a URL, and the client keeps nothing.
 * Every method rejects with an `ApiError` (`code` is the stable code, `errors` the per-path problems of a 400 QUERY_INVALID).
 */

/** The kinds of data item; `tableOrView` is a legacy table without a recorded kind. */
export type DataItemKind = 'table' | 'view' | 'indexedView' | 'materializedView' | 'tableOrView' | 'query';

/** Where an item stands against the connection's approval. */
export type DataItemStatus = 'approved' | 'draft' | 'waitingForApproval' | 'removedWhenApproved';

/** One declared input of a query. */
export interface DataItemInput {
  name: string;
  type: string;
  required: boolean;
  sensitive: boolean;
}

/** One output column of an item. */
export interface DataItemColumn {
  name: string;
  type: string;
  sensitive: boolean;
}

/** One row of the Data tab. */
export interface DataItem {
  key: string;
  displayName: string;
  description: string;
  kind: DataItemKind | string;
  /** schema.object for a table or view, else null. */
  schemaObject: string | null;
  /** The tables and views a query reads, or null (also null for a caller who may not see the SQL). */
  readsFrom: string[] | null;
  inputs: DataItemInput[];
  columns: DataItemColumn[];
  /** The query text for a query, only for holders of connectors.manage or connectors.publish. */
  sql: string | null;
  status: DataItemStatus | string;
}

/** The Data tab's list. */
export interface DataItemList {
  items: DataItem[];
  /** True when the caller may change data items (connectors.manage, connection not archived). */
  canEdit: boolean;
  /** False for a legacy connection on a shared definition: read-only here. */
  owned: boolean;
  submission: { submissionId: string; status: string } | null;
}

/** The query parameter types the server accepts. */
export type QueryParameterType = 'string' | 'integer' | 'number' | 'boolean' | 'date' | 'date-time' | 'uuid';

/** One declared query input in a save, check or test body. */
export interface QueryParameterInput {
  name: string;
  type: QueryParameterType | string;
  required: boolean;
  maxLength?: number;
  precision?: number;
  scale?: number;
  sensitive?: boolean;
}

/** One declared output column in a save or test body. */
export interface QueryColumnInput {
  name: string;
  type: string;
  sensitive?: boolean;
}

/** The answer of the pure query check (no database is touched). */
export interface QueryCheckResult {
  accepted: boolean;
  /** QUERY_NOT_READ_ONLY, COMMENT_NOT_ALLOWED, PARAMETER_NOT_DECLARED, PARAMETER_UNUSED, SQL_TOO_LONG and the other validator codes, when refused. */
  code: string | null;
  position: number | null;
  message: string | null;
  inputsFound: string[];
  readsFrom: string[];
}

/** The body of a query save (a new query has no key). */
export interface SaveQueryInput {
  key?: string;
  displayName: string;
  description: string;
  sql: string;
  parameters: QueryParameterInput[];
  columns: QueryColumnInput[];
  limit?: number;
  timeoutSeconds?: number;
}

/** What a data change answers. */
export interface DataChangeResult {
  connectionId: string;
  revisionId: string;
  definitionVersionId: string;
  action: string;
  keys: string[];
  itemCount: number;
  saved: boolean;
  replacedKey: string | null;
}

/** The body of a query test run. */
export interface QueryTestInput {
  sql: string;
  parameters: QueryParameterInput[];
  /** Test value per input name, as scalars. Held only in component state; never stored. */
  sampleValues: Record<string, string | number | boolean | null>;
  columns?: { name: string; sensitive: true }[];
}

/** One result column of a test run. */
export interface QueryTestColumn {
  name: string;
  sqlType: string;
  readable: boolean;
}

/** What a finished (or running) query test returns. */
export interface QueryTestResult {
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Expired' | string;
  outcomeCode: string | null;
  message: string | null;
  columns: QueryTestColumn[];
  columnsTruncated: boolean;
  /** One array per row, cells as text or null. Shown as text only. */
  rows: (string | null)[][];
  rowCount: number | null;
  truncated: boolean;
  cellsTruncated: boolean;
  elapsedMs: number | null;
  writeRights: { checked: boolean; warnings: string[]; loginCanWrite: boolean } | null;
  expired: boolean;
}

/** The data-tab calls. */
export interface IConnectionDataClient {
  /** Lists the connection's data items with their statuses (agents.view). */
  listDataItems(connectionId: string): Promise<DataItemList>;
  /** Checks query text without touching a database (connectors.manage). 429 `CHECK_RATE_LIMITED`. */
  checkQuery(connectionId: string, body: { sql: string; parameters?: QueryParameterInput[] }): Promise<QueryCheckResult>;
  /** Saves a query into the connection's Draft. */
  saveQuery(connectionId: string, body: SaveQueryInput): Promise<DataChangeResult>;
  /** Adds the ticked items of a finished Discover job to the Draft. */
  addTables(connectionId: string, body: { jobId: string; keys: string[] }): Promise<DataChangeResult>;
  /** Removes an item from the Draft. */
  removeItem(connectionId: string, key: string): Promise<DataChangeResult>;
  /** Requests a query test (202). */
  requestQueryTest(connectionId: string, body: QueryTestInput): Promise<{ jobId: string }>;
  /** Reads a query test; only its requester may. */
  getQueryTest(connectionId: string, jobId: string): Promise<QueryTestResult>;
}
