/**
 * File: HttpConnectorCatalogClient.ts
 * Added 2026-11-13 (build-library-console). The real `IConnectorCatalogClient`, over the Gateway's read-only
 * `GET /api/v1/connector-catalog`, through the shared `apiFetch`.
 */
import { apiFetch } from './httpClient';
import type { ConnectorEntry, IConnectorCatalogClient } from './IConnectorCatalogClient';

/** HTTP-backed `IConnectorCatalogClient`. */
export class HttpConnectorCatalogClient implements IConnectorCatalogClient {
  /**
   * Lists the registered connectors.
   * @returns The catalog entries.
   * @remarks Steps: GET the catalog route and unwrap its `connectors` array.
   */
  async listConnectors(): Promise<ConnectorEntry[]> {
    const body = await apiFetch<{ connectors: ConnectorEntry[] }>('/api/v1/connector-catalog');
    return body.connectors;
  }
}
