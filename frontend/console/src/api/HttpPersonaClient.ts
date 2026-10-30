/**
 * File: HttpPersonaClient.ts
 * The real `IPersonaClient` implementation, against the real Gateway routes in `PersonasController.cs`.
 */
import { apiFetch } from './httpClient';
import type { IPersonaClient, Persona } from './IPersonaClient';

/** HTTP-backed `IPersonaClient`. */
export class HttpPersonaClient implements IPersonaClient {
  /** @inheritdoc */
  listPersonas(): Promise<Persona[]> {
    return apiFetch<Persona[]>('/api/v1/personas');
  }

  /** @inheritdoc */
  listAssigned(userId: string): Promise<Persona[]> {
    return apiFetch<Persona[]>(`/api/v1/personas/assigned/${encodeURIComponent(userId)}`);
  }

  /** @inheritdoc */
  assign(userId: string, personaRoleId: string): Promise<void> {
    return apiFetch('/api/v1/personas/assign', { method: 'POST', body: { userId, personaRoleId } });
  }

  /** @inheritdoc */
  revoke(userId: string, personaRoleId: string): Promise<void> {
    return apiFetch('/api/v1/personas/revoke', { method: 'POST', body: { userId, personaRoleId } });
  }
}
