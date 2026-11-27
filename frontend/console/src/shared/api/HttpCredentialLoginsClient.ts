/**
 * File: HttpCredentialLoginsClient.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The real `ICredentialLoginsClient` over `/api/v1/credential-logins`
 * through the shared `apiFetch`. The user name and password appear only in the request body of add and replace: never in a URL,
 * never in storage, never logged here. Responses carry names only.
 */
import { apiFetch } from './httpClient';
import type { AddLoginInput, AddedLogin, ICredentialLoginsClient, LoginCapabilities, LoginConnectionType, LoginUsage, SavedLogin } from './ICredentialLoginsClient';

const LOGINS = '/api/v1/credential-logins';

/** HTTP-backed `ICredentialLoginsClient`. */
export class HttpCredentialLoginsClient implements ICredentialLoginsClient {
  /**
   * Reads whether logins can be added from the Console.
   * @returns canAdd and the reason code when not.
   */
  getCapabilities(): Promise<LoginCapabilities> {
    return apiFetch<LoginCapabilities>(`${LOGINS}/capabilities`);
  }

  /**
   * Lists the saved logins of a connection type.
   * @param connectionType browser, sql-server or mailbox.
   * @returns The saved logins by name (no value).
   */
  list(connectionType: LoginConnectionType): Promise<SavedLogin[]> {
    return apiFetch<SavedLogin[]>(`${LOGINS}?connectionType=${encodeURIComponent(connectionType)}`);
  }

  /**
   * Adds a login.
   * @param input The type, the connection name, the login name, the user name and the password (body only).
   * @returns The new login's names.
   */
  add(input: AddLoginInput): Promise<AddedLogin> {
    return apiFetch<AddedLogin>(LOGINS, { method: 'POST', body: input });
  }

  /**
   * Replaces a saved login's stored user name and password.
   * @param assetId The Credential asset.
   * @param input The new user name and password (body only).
   */
  async replace(assetId: string, input: { username: string; password: string }): Promise<void> {
    await apiFetch<void>(`${LOGINS}/${encodeURIComponent(assetId)}`, { method: 'PUT', body: input });
  }

  /**
   * Reads where a login is used.
   * @param assetId The Credential asset.
   * @returns Its name, kind, scope, last change and the connections it signs in to (no value).
   */
  getUsage(assetId: string): Promise<LoginUsage> {
    return apiFetch<LoginUsage>(`${LOGINS}/${encodeURIComponent(assetId)}/usage`);
  }
}
