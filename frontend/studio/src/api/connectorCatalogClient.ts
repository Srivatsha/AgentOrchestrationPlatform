// File: connectorCatalogClient.ts
// Client for the real GET /api/v1/connector-catalog endpoint added to AgentPlatform.WebApiGateway
// under this chunk's dispatch brief (Architect decision (3)) - this is THE palette seed described
// by component-technical-specification.md §2 Deliverable 1; see
// ConnectorCatalogIntegrationTests.cs (tests/AgentPlatform.WebApiGateway.Tests) for the real-DB
// proof that endpoint actually returns build-data-model-migrations' own seeded rows.

import { WEB_API_GATEWAY_BASE_URL } from './config';

/** One catalog entry - mirrors ConnectorCatalogEntryHttpDto exactly. */
export interface ConnectorCatalogEntry {
  readonly connectorType: string;
  readonly displayName: string;
  readonly version: string;
  readonly capabilities: readonly string[];
}

/**
 * Fetches the real connector catalog.
 *
 * Steps:
 * 1. GET the endpoint with the caller's bearer token attached.
 * 2. Throw with the response status on a non-OK result - callers (useConnectorCatalog) catch this
 *    and fall back to an empty catalog, which schemaValidation.ts's own "empty enum means
 *    unconstrained" rule treats as "not yet known," never as "reject every ConnectorType."
 */
export async function fetchConnectorCatalog(accessToken: string): Promise<readonly ConnectorCatalogEntry[]> {
  const response = await fetch(`${WEB_API_GATEWAY_BASE_URL}/api/v1/connector-catalog`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });

  if (!response.ok) {
    throw new Error(`Connector catalog request failed: HTTP ${response.status}`);
  }

  const body = (await response.json()) as { connectors: ConnectorCatalogEntry[] };
  return body.connectors;
}
