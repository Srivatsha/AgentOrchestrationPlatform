/**
 * File: SignInStep.test.tsx
 * Added 2026-11-27 (build-project-connections revision 3 contract fix). Component tests of the Sign-in step's saved-login list: a mailbox asks the server for
 * the logins that fit its protocol (a Microsoft 365 mailbox lists only Microsoft 365 app logins, an IMAP one only password logins, both decided by the server),
 * every option shows its vault chip from the list data without any per-login request, and a Microsoft 365 mailbox's New login offers the Microsoft 365 app kind.
 * Nothing here has a username, password or secret.
 */
import { screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { SavedLogin } from '@/shared/api/ICredentialLoginsClient';
import { renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeLoginsClient } from '@/shared/test/connectionWizardFixtures';
import { SignInStep } from './SignInStep';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

const APP_LOGIN: SavedLogin = {
  assetId: 'asset-app', name: 'Graph app login', projectId: null, targetType: 'Mailbox', scopeName: 'graph-app', connectionCount: 0,
  kind: 'Microsoft365App', kindLabel: 'Microsoft 365 app', vault: { status: 'Done', result: 'Absent', checkedAt: '2026-11-27T08:00:00Z' },
};

/** Mounts the step for a mailbox of the given protocol. */
function mount(protocol: string, list = vi.fn().mockResolvedValue([APP_LOGIN]), choice: 'saved' | 'add' = 'saved') {
  const logins = fakeLoginsClient({ list });
  renderFramework(<SignInStep connectionType="mailbox" connectionName="AP inbox" mailboxProtocol={protocol} scope="" choice={choice} problem={null} onChoice={vi.fn()} onScope={vi.fn()} />, {
    codes: MANAGE,
    clients: { credentialLoginsClient: logins },
  });
  return logins;
}

describe('SignInStep saved logins', () => {
  it('asks for the logins that fit a Microsoft 365 mailbox and shows the vault chip from the list, with no per-login request', async () => {
    const logins = mount('graph');
    await screen.findByRole('option', { name: 'Graph app login (used by 0 connections) · Not in the vault yet' });
    expect(logins.list).toHaveBeenCalledWith('mailbox', 'graph');
    expect(logins.getVaultCheck).not.toHaveBeenCalled();
  });

  it('asks for the IMAP logins for an IMAP mailbox', async () => {
    const logins = mount('imap', vi.fn().mockResolvedValue([]));
    await screen.findByText(/No saved logins for this kind of connection yet/);
    expect(logins.list).toHaveBeenCalledWith('mailbox', 'imap');
  });

  it('offers only the Microsoft 365 app kind for New login on a Microsoft 365 mailbox', async () => {
    mount('graph', undefined, 'add');
    expect(Array.from((await screen.findByLabelText('Kind') as HTMLSelectElement).options).map((o) => o.textContent)).toEqual(['Microsoft 365 app']);
  });
});

