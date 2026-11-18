// File: connectorCatalogClient.ts
// Client for the real GET /api/v1/connector-catalog endpoint - THE palette seed described by
// component-technical-specification.md §2 Deliverable 1; see
// ConnectorCatalogIntegrationTests.cs (tests/AgentPlatform.WebApiGateway.Tests) for the real-DB
// proof that endpoint actually returns build-data-model-migrations' own seeded rows.
//
// Adapted (2026-10-30) for the Console merge: calls through Console's own `apiFetch`
// (frontend/console/src/shared/api/httpClient.ts) instead of a standalone `fetch` + manual bearer token,
// since the Gateway is reached via Console's same-origin `/api` Vite proxy here, and the signed-in
// session's token is already attached by `apiFetch` itself.

import { apiFetch } from '@/shared/api/httpClient';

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
 * 1. GET the endpoint through `apiFetch` (bearer token attached automatically from the signed-in
 *    session).
 * 2. Throw with the response status on a non-OK result - callers (useConnectorCatalog) catch this
 *    and fall back to an empty catalog, which schemaValidation.ts's own "empty enum means
 *    unconstrained" rule treats as "not yet known," never as "reject every ConnectorType."
 */
export async function fetchConnectorCatalog(): Promise<readonly ConnectorCatalogEntry[]> {
  const body = await apiFetch<{ connectors: ConnectorCatalogEntry[] }>('/api/v1/connector-catalog');
  return body.connectors;
}
