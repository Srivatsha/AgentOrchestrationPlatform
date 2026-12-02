/**
 * File: HttpCapabilityTypesClient.ts
 * Added 2026-12-02 (build-capabilities-17d). The real `ICapabilityTypesClient` over `GET /api/v1/capability-types`, through the shared
 * `apiFetch` (bearer token, same-origin `/api` proxy, ProblemDetails mapped to `ApiError`). The list is data on the server; this
 * client only unwraps it.
 */
import { apiFetch } from './httpClient';
import type { CapabilityType, ICapabilityTypesClient } from './ICapabilityTypesClient';

/** HTTP-backed `ICapabilityTypesClient`. */
export class HttpCapabilityTypesClient implements ICapabilityTypesClient {
  /**
   * Lists the capability types.
   * @returns The types with their operations, in the server's order.
   * @remarks Steps: GET the route; the answer is `{ items: [...] }`; return the items (an absent list is empty).
   */
  async listTypes(): Promise<CapabilityType[]> {
    const body = await apiFetch<{ items?: CapabilityType[] }>('/api/v1/capability-types');
    return Array.isArray(body?.items) ? body.items : [];
  }
}
