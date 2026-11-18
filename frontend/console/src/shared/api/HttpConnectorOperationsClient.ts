/**
 * File: HttpConnectorOperationsClient.ts
 * Added 2026-11-14 (build-connector-operations-catalog). The real `IConnectorOperationsClient`, over the Gateway's
 * `GET /api/v1/connectors` and `GET /api/v1/connectors/{type}/operations`, through the shared `apiFetch` (bearer
 * token, 403 as kind `forbidden`, same-origin `/api` proxy).
 */
import { apiFetch } from './httpClient';
import type { ConnectorOperation, ConnectorSummary, IConnectorOperationsClient } from './IConnectorOperationsClient';

/** HTTP-backed `IConnectorOperationsClient`. */
export class HttpConnectorOperationsClient implements IConnectorOperationsClient {
  /**
   * Lists the connectors with counts.
   * @returns One summary per connector.
   */
  listConnectorSummaries(): Promise<ConnectorSummary[]> {
    return apiFetch<ConnectorSummary[]>('/api/v1/connectors');
  }

  /**
   * Lists one connector's operations.
   * @param connectorType The connector type key (URL-encoded).
   * @returns The operations, unwrapped from the response's `operations` array.
   */
  async listOperations(connectorType: string): Promise<ConnectorOperation[]> {
    const body = await apiFetch<{ connectorType: string; operations: ConnectorOperation[] }>(`/api/v1/connectors/${encodeURIComponent(connectorType)}/operations`);
    return body.operations;
  }
}
