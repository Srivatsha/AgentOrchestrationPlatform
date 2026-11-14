/**
 * File: IConnectorCatalogClient.ts
 * Added 2026-11-13 (build-library-console). The Agent Hub's read-only contract for the connector catalog
 * (`GET /api/v1/connector-catalog`). The server exposes only the type, display name, version and capabilities;
 * there are no operations or scope hints, so none are shown. The Studio palette keeps its own fetcher.
 */

/** One registered connector. */
export interface ConnectorEntry {
  connectorType: string;
  displayName: string;
  version: string;
  capabilities: string[];
}

/** Read-only connector catalog access. Rejects with an `ApiError` (a 403 has kind `forbidden`). */
export interface IConnectorCatalogClient {
  /** Lists every connector registered in the platform. */
  listConnectors(): Promise<ConnectorEntry[]>;
}
