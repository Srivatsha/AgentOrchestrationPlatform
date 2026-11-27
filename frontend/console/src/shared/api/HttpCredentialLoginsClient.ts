/**
 * File: HttpCredentialLoginsClient.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The real `ICredentialLoginsClient` over `/api/v1/credential-logins`
 * through the shared `apiFetch`. Revision 3: no request here carries a user name, password or any value; replace is gone (the
 * route answers 410). Responses carry names only.
 */
import { apiFetch } from './httpClient';
import type { AddLoginInput, AddedLogin, ICredentialLoginsClient, LoginCapabilities, LoginConnectionType, LoginUsage, SavedLogin, VaultCheckState } from './ICredentialLoginsClient';

const LOGINS = '/api/v1/credential-logins';

/** HTTP-backed `ICredentialLoginsClient`. */
export class HttpCredentialLoginsClient implements ICredentialLoginsClient {
  /**
   * Reads whether this caller may create a login.
   * @returns canAdd and the reason code when not.
   */
  getCapabilities(): Promise<LoginCapabilities> {
    return apiFetch<LoginCapabilities>(`${LOGINS}/capabilities`);
  }

  /**
   * Lists the saved logins of a connection type.
   * @param connectionType browser, sql-server or mailbox.
   * @param mailboxProtocol For a mailbox: imap or graph, so the server offers only logins that fit (a Microsoft 365 mailbox never a password login).
   * @returns The saved logins by name, each with its kind and vault state (no value).
   */
  list(connectionType: LoginConnectionType, mailboxProtocol?: 'imap' | 'graph'): Promise<SavedLogin[]> {
    const protocol = connectionType === 'mailbox' && mailboxProtocol ? `&mailboxProtocol=${encodeURIComponent(mailboxProtocol)}` : '';
    return apiFetch<SavedLogin[]>(`${LOGINS}?connectionType=${encodeURIComponent(connectionType)}${protocol}`);
  }

  /**
   * Creates a login (a pointer; nothing goes to the vault).
   * @param input The connection (id, or type and name), the login name, the kind and the optional project.
   * @returns The new login's names, the vault entry name and the fields to store.
   */
  add(input: AddLoginInput): Promise<AddedLogin> {
    return apiFetch<AddedLogin>(LOGINS, { method: 'POST', body: input });
  }

  /**
   * Reads where a login is used.
   * @param assetId The Credential asset.
   * @returns Its name, kind, scope, last change and the connections it signs in to (no value).
   */
  getUsage(assetId: string): Promise<LoginUsage> {
    return apiFetch<LoginUsage>(`${LOGINS}/${encodeURIComponent(assetId)}/usage`);
  }

  /**
   * Asks the Credential Broker whether the login is in the vault.
   * @param assetId The Credential asset.
   * @returns The check id (202).
   */
  requestVaultCheck(assetId: string): Promise<{ checkId: string }> {
    return apiFetch<{ checkId: string }>(`${LOGINS}/${encodeURIComponent(assetId)}/vault-check`, { method: 'POST' });
  }

  /**
   * Reads the latest vault check of the login.
   * @param assetId The Credential asset.
   * @returns Its status, result and time.
   */
  getVaultCheck(assetId: string): Promise<VaultCheckState> {
    return apiFetch<VaultCheckState>(`${LOGINS}/${encodeURIComponent(assetId)}/vault-check`);
  }
}
