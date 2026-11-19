/**
 * File: SecretHealthBadge.test.tsx
 * Added 2026-11-18 (build-vault-secrets). The Admin-only secret-health badge over a faked client.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { SecretHealthBadge } from './SecretHealthBadge';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { ISecretHealthClient, SecretHealthItem } from '@/shared/api/ISecretHealthClient';

/** Renders the badge for `codes` with a client returning `result` (or rejecting). */
function setup(codes: string[], result: SecretHealthItem[] | Error) {
  const getSecretHealth = vi.fn(() => (result instanceof Error ? Promise.reject(result) : Promise.resolve(result)));
  const client: ISecretHealthClient = { getSecretHealth };
  render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ secretHealthClient: client }}>
        <MemoryRouter>
          <SecretHealthBadge />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return getSecretHealth;
}

const ADMIN = ['personas.manage'];
const ok = { name: 'artifacts/kek-ring', state: 'Ok', reason: 'None' } as const;

describe('SecretHealthBadge', () => {
  it('shows Rotation needed for an Admin and lists names with reasons', async () => {
    setup(ADMIN, [{ name: 'artifacts/kek-ring', state: 'RotationNeeded', reason: 'SingleKeyOnly' }]);
    await userEvent.click(await screen.findByRole('button', { name: 'Key rotation needed (1)' }));
    expect(screen.getByText('artifacts/kek-ring')).toBeInTheDocument();
    expect(screen.getByText('Only one key is left; add a second.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'How to rotate, step by step' })).toHaveAttribute('href', '/help/key-rotation');
  });

  it('shows refused over rotation', async () => {
    setup(ADMIN, [
      { name: 'a', state: 'RotationNeeded', reason: 'KeyTooOld' },
      { name: 'b', state: 'RefusedRefresh', reason: 'DroppedKeyInUse' },
    ]);
    expect(await screen.findByRole('button', { name: 'Key refresh refused (2)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Key rotation needed/ })).not.toBeInTheDocument();
  });

  it('is hidden when everything is Ok', async () => {
    const fn = setup(ADMIN, [ok]);
    await waitFor(() => expect(fn).toHaveBeenCalled());
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('is hidden and makes no request for a non-Admin', async () => {
    const fn = setup(['llm.settings.manage'], [{ name: 'a', state: 'RotationNeeded', reason: 'KeyTooOld' }]);
    await new Promise<void>((r) => setTimeout(r, 20));
    expect(fn).not.toHaveBeenCalled();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('is hidden on error', async () => {
    const fn = setup(ADMIN, new Error('403'));
    await waitFor(() => expect(fn).toHaveBeenCalled());
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });
});
