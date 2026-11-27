/**
 * File: vaultWords.ts
 * Added 2026-11-26 (build-project-connections revision 3, R3-B7). The plain words of a login's vault status and of New login, in one place so the link
 * dialog, the wizard's Sign-in step and the Credential asset page say the same thing: the status chip text and tone for a vault check
 * ("In the vault", "Not in the vault yet", "Not checked yet", "Checking...", "Could not check"), which kind of login a connection accepts, and how
 * a refused check is worded. Nothing here can hold a secret: it names logins and entries only by what the server returned.
 */
import { ApiError } from '@/shared/api/errors';
import type { LoginKind, VaultCheckState } from '@/shared/api/ICredentialLoginsClient';
import type { StatusLineTone } from '@/shared/ui';

/** The sentence of an intake paused (or a cycle that stopped) with reason LOGIN_NOT_IN_VAULT. */
export const LOGIN_NOT_IN_VAULT_TEXT = 'The mailbox login is not in the vault yet. Ask your vault team to store it, then start the intake again.';

/** The chip words and tone of a vault status. */
export interface VaultChip {
  label: string;
  tone: StatusLineTone;
}

/**
 * Words the latest vault check of a login.
 * @param state The latest check, or null while it is being read.
 * @returns The chip label and tone: Present is "In the vault", Absent "Not in the vault yet", notChecked "Not checked yet", Pending "Checking...", Unknown or Failed "Could not check".
 */
export function vaultChip(state: Pick<VaultCheckState, 'status' | 'result'> | null): VaultChip {
  if (!state) return { label: 'Checking...', tone: 'neutral' };
  if (state.status === 'Pending') return { label: 'Checking...', tone: 'neutral' };
  if (state.status === 'notChecked') return { label: 'Not checked yet', tone: 'neutral' };
  if (state.status === 'Failed' || state.result === 'Unknown' || state.result === null) return { label: 'Could not check', tone: 'warning' };
  if (state.result === 'Present') return { label: 'In the vault', tone: 'success' };
  return { label: 'Not in the vault yet', tone: 'warning' };
}

/** The kind of login a connection accepts, with the label the Console shows. */
export interface OfferedKind {
  kind: LoginKind;
  label: string;
}

/**
 * Works out the one kind of login a connection accepts.
 * @param typeKey The connection type key (browser, sql-server or mailbox).
 * @param offeredKindLabel The kind label the link choices offered ("Microsoft 365 app", "SQL login", ...), or null.
 * @param mailboxProtocol For a mailbox before it exists: imap or graph.
 * @returns Microsoft 365 app for a Microsoft 365 mailbox, otherwise Username and password (SQL Server, Browser, IMAP mailbox).
 */
export function offeredKind(typeKey: string, offeredKindLabel: string | null | undefined, mailboxProtocol?: string | null): OfferedKind {
  const m365 = (typeKey === 'mailbox' && mailboxProtocol === 'graph') || offeredKindLabel === 'Microsoft 365 app';
  return m365 ? { kind: 'Microsoft365App', label: 'Microsoft 365 app' } : { kind: 'UsernamePassword', label: 'Username and password' };
}

/**
 * Maps the kind code the server offers (the link choices' `offeredKind`) to the kind and label the Console shows.
 * @param code The kind code from the server (UsernamePassword, Microsoft365App or ApiCredential), or null.
 * @returns The kind and its label; null when the server offered none.
 */
export function offeredKindFromCode(code: string | null | undefined): OfferedKind | null {
  switch (code) {
    case 'Microsoft365App':
      return { kind: 'Microsoft365App', label: 'Microsoft 365 app' };
    case 'ApiCredential':
      return { kind: 'ApiCredential', label: 'API credential' };
    case 'UsernamePassword':
      return { kind: 'UsernamePassword', label: 'Username and password' };
    default:
      return null;
  }
}

/**
 * Words a refused vault check request.
 * @param e The error the client threw.
 * @returns The server's own plain detail when it sent one (a 429 says when to try again), otherwise a short sentence.
 */
export function describeVaultCheckFailure(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.detail && e.detail.trim() !== '') return e.detail;
    if (e.code === 'VAULT_CHECK_RATE_LIMITED' || e.status === 429) return 'The vault was checked too often just now. Wait a few minutes and try again.';
    if (e.status === 403 || e.status === 404) return 'You cannot check the vault for this login.';
  }
  return 'The vault could not be checked right now. Try again in a moment.';
}
