/**
 * File: HttpConnectionDataClient.ts
 * Added 2026-11-27 (build-project-connections-b, B4). The real `IConnectionDataClient` over the Gateway routes under
 * `api/v1/connections/{id}/` (`data-items`, `queries/check`, `query-tests`), through the shared `apiFetch` (bearer token, errors as `ApiError`).
 * Bodies hold what the user typed (query text, test values); nothing goes in a URL but ids and an item key, and nothing is stored here.
 */
import { apiFetch } from './httpClient';
import type {
  DataChangeResult,
  DataItemList,
  IConnectionDataClient,
  QueryCheckResult,
  QueryParameterInput,
  QueryTestInput,
  QueryTestResult,
  SaveQueryInput,
} from './IConnectionDataClient';

const CONNS = '/api/v1/connections';

/** Encodes one path segment. */
const seg = (id: string) => encodeURIComponent(id);

/** HTTP-backed `IConnectionDataClient`. */
export class HttpConnectionDataClient implements IConnectionDataClient {
  /**
   * Lists the data items.
   * @param connectionId The connection.
   * @returns The items, whether the caller may edit, whether the definition is owned, and any submission.
   */
  listDataItems(connectionId: string): Promise<DataItemList> {
    return apiFetch<DataItemList>(`${CONNS}/${seg(connectionId)}/data-items`);
  }

  /**
   * Checks query text (pure; no database).
   * @param connectionId The connection.
   * @param body The query text and optionally its declared inputs.
   * @returns Accepted or a code with a position, the inputs found and the tables read.
   */
  checkQuery(connectionId: string, body: { sql: string; parameters?: QueryParameterInput[] }): Promise<QueryCheckResult> {
    return apiFetch<QueryCheckResult>(`${CONNS}/${seg(connectionId)}/queries/check`, { method: 'POST', body });
  }

  /**
   * Saves a query into the Draft.
   * @param connectionId The connection.
   * @param body The query.
   * @returns What was saved.
   */
  saveQuery(connectionId: string, body: SaveQueryInput): Promise<DataChangeResult> {
    return apiFetch<DataChangeResult>(`${CONNS}/${seg(connectionId)}/data-items/queries`, { method: 'PUT', body });
  }

  /**
   * Adds discovered tables and views.
   * @param connectionId The connection.
   * @param body The finished Discover job and the keys ticked.
   * @returns What was saved.
   */
  addTables(connectionId: string, body: { jobId: string; keys: string[] }): Promise<DataChangeResult> {
    return apiFetch<DataChangeResult>(`${CONNS}/${seg(connectionId)}/data-items/tables`, { method: 'POST', body });
  }

  /**
   * Removes an item from the Draft.
   * @param connectionId The connection.
   * @param key The item key.
   * @returns What was saved.
   */
  removeItem(connectionId: string, key: string): Promise<DataChangeResult> {
    return apiFetch<DataChangeResult>(`${CONNS}/${seg(connectionId)}/data-items/${seg(key)}`, { method: 'DELETE' });
  }

  /**
   * Requests a query test run.
   * @param connectionId The connection.
   * @param body The query, its inputs and the test values (sent once, never stored by the Console).
   * @returns The job id (202).
   */
  requestQueryTest(connectionId: string, body: QueryTestInput): Promise<{ jobId: string }> {
    return apiFetch<{ jobId: string }>(`${CONNS}/${seg(connectionId)}/query-tests`, { method: 'POST', body });
  }

  /**
   * Reads a query test.
   * @param connectionId The connection.
   * @param jobId The job.
   * @returns Status, columns and at most 10 rows while the result is kept.
   */
  getQueryTest(connectionId: string, jobId: string): Promise<QueryTestResult> {
    return apiFetch<QueryTestResult>(`${CONNS}/${seg(connectionId)}/query-tests/${seg(jobId)}`);
  }
}
