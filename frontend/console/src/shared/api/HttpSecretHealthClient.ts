/**
 * File: HttpSecretHealthClient.ts
 * The real `ISecretHealthClient`, against `GET /api/v1/admin/secret-health` (build-vault-secrets).
 */
import { apiFetch } from './httpClient';
import type { ISecretHealthClient, SecretHealthItem } from './ISecretHealthClient';

/** HTTP-backed `ISecretHealthClient`. */
export class HttpSecretHealthClient implements ISecretHealthClient {
  /**
   * Fetches the secret-health list.
   * @returns The items (names, state and reason only).
   * @remarks Steps: 1. GET the endpoint. 2. Unwrap `items`.
   */
  async getSecretHealth(): Promise<SecretHealthItem[]> {
    const body = await apiFetch<{ items: SecretHealthItem[] }>('/api/v1/admin/secret-health');
    return body.items ?? [];
  }
}
