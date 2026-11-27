/**
 * File: vaultWords.test.ts
 * Added 2026-11-26 (build-project-connections revision 3, R3-B7). Tests of the pure words of a login's vault status: the chip label and tone for every answer
 * of the check (Present, Absent, Unknown, Failed, Pending, not checked yet), the one kind of login each connection accepts, the wording of a refused check
 * (the server's own sentence wins), and the plain sentence of an intake paused with LOGIN_NOT_IN_VAULT (pause reason and last cycle).
 */
import { describe, expect, it } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { describePausedReason } from '../intake/intakeModel';
import { LOGIN_NOT_IN_VAULT_TEXT, describeVaultCheckFailure, offeredKind, offeredKindFromCode, vaultChip } from './vaultWords';

const state = (status: 'notChecked' | 'Pending' | 'Done' | 'Failed', result: 'Present' | 'Absent' | 'Unknown' | null) => ({ status, result, checkedAt: null, checkId: null });

describe('vaultChip', () => {
  it('words every answer of the check', () => {
    expect(vaultChip(state('Done', 'Present'))).toEqual({ label: 'In the vault', tone: 'success' });
    expect(vaultChip(state('Done', 'Absent'))).toEqual({ label: 'Not in the vault yet', tone: 'warning' });
    expect(vaultChip(state('notChecked', null)).label).toBe('Not checked yet');
    expect(vaultChip(state('Pending', null)).label).toBe('Checking...');
    expect(vaultChip(null).label).toBe('Checking...');
    expect(vaultChip(state('Done', 'Unknown')).label).toBe('Could not check');
    expect(vaultChip(state('Failed', null)).label).toBe('Could not check');
  });
});

describe('offeredKind', () => {
  it('offers Username and password for SQL Server, Browser and an IMAP mailbox, and Microsoft 365 app for Graph', () => {
    expect(offeredKind('sql-server', 'SQL login')).toEqual({ kind: 'UsernamePassword', label: 'Username and password' });
    expect(offeredKind('browser', null).kind).toBe('UsernamePassword');
    expect(offeredKind('mailbox', null, 'imap').kind).toBe('UsernamePassword');
    expect(offeredKind('mailbox', null, 'graph')).toEqual({ kind: 'Microsoft365App', label: 'Microsoft 365 app' });
    expect(offeredKind('mailbox', 'Microsoft 365 app').kind).toBe('Microsoft365App');
  });
});

describe('offeredKindFromCode', () => {
  it('maps the server kind code to the kind and its label, and null to null', () => {
    expect(offeredKindFromCode('Microsoft365App')).toEqual({ kind: 'Microsoft365App', label: 'Microsoft 365 app' });
    expect(offeredKindFromCode('UsernamePassword')).toEqual({ kind: 'UsernamePassword', label: 'Username and password' });
    expect(offeredKindFromCode('ApiCredential')?.kind).toBe('ApiCredential');
    expect(offeredKindFromCode(null)).toBeNull();
    expect(offeredKindFromCode('Other')).toBeNull();
  });
});

describe('describeVaultCheckFailure', () => {
  it('uses the server sentence, with a fallback for a 429 and a generic line', () => {
    const limited = new ApiError('slow', 429, 'unknown', 'VAULT_CHECK_RATE_LIMITED');
    expect(describeVaultCheckFailure(limited)).toMatch(/too often/);
    limited.detail = 'Try again in 5 minutes.';
    expect(describeVaultCheckFailure(limited)).toBe('Try again in 5 minutes.');
    expect(describeVaultCheckFailure(new Error('x'))).toMatch(/could not be checked/);
  });
});

describe('LOGIN_NOT_IN_VAULT wording', () => {
  it('says plainly that the mailbox login is not in the vault yet, for the pause reason', () => {
    expect(LOGIN_NOT_IN_VAULT_TEXT).toBe('The mailbox login is not in the vault yet. Ask your vault team to store it, then start the intake again.');
    expect(describePausedReason('LOGIN_NOT_IN_VAULT')).toBe(LOGIN_NOT_IN_VAULT_TEXT);
  });
});
