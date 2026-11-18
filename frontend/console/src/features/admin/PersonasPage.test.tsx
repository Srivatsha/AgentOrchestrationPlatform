/**
 * File: PersonasPage.test.tsx
 * Added 2026-11-08 (build-console-design-system). Component test for the Personas page with the
 * `IPersonaClient` faked: the page header and actions render, and the revoke dialog's submit is the
 * solid danger button while the assign dialog's submit stays primary.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { PersonasPage } from './PersonasPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IPersonaClient } from '@/shared/api/IPersonaClient';
import { FakeAdminUsersClient } from '@/shared/test/fakeClients';
import { ALL_CODES, AuthContextTestHarness, codesFor } from '@/features/auth/testHarness';

/** Renders the page over a fake client with one persona. */
function renderPage(codes: readonly string[] = ALL_CODES) {
  const personaClient = {
    listPersonas: vi.fn(async () => [{ roleId: 'r1', name: 'Admin', permissionCodes: [PERMISSIONS.runsView] }]),
    listAssigned: vi.fn(),
    assign: vi.fn(),
    revoke: vi.fn(),
  } as unknown as IPersonaClient;
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ personaClient, adminUsersClient: new FakeAdminUsersClient() }}>
          <PersonasPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('PersonasPage', () => {
  it('shows the page heading and both actions', async () => {
    renderPage();
    expect(await screen.findByRole('heading', { level: 1, name: 'Personas' })).toBeInTheDocument();
    expect(screen.getByRole('toolbar', { name: 'Persona actions' })).toBeInTheDocument();
  });

  it('styles the revoke submit as the danger button and the grant submit as primary', async () => {
    renderPage();
    await screen.findByText('Admin');
    fireEvent.click(screen.getByRole('button', { name: 'Revoke persona' }));
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Revoke persona' })).toHaveClass('btn-danger');
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    fireEvent.click(screen.getByRole('button', { name: 'Assign persona' }));
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Grant persona' })).toHaveClass('btn-primary');
  });
});

describe('PersonasPage permission gating', () => {
  it('shows Assign and Revoke to a user holding the permission', async () => {
    renderPage(codesFor('persona.assign', 'persona.revoke'));
    await screen.findByText('Admin');
    expect(screen.getByRole('button', { name: 'Assign persona' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Revoke persona' })).toBeInTheDocument();
    expect(screen.queryByText(/do not allow assigning or revoking/)).not.toBeInTheDocument();
  });

  it('hides both actions and the toolbar and shows a read-only note when none is allowed', async () => {
    renderPage([]);
    await screen.findByText('Admin');
    expect(screen.queryByRole('button', { name: 'Assign persona' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Revoke persona' })).not.toBeInTheDocument();
    expect(screen.queryByRole('toolbar', { name: 'Persona actions' })).not.toBeInTheDocument();
    expect(screen.getByText(/do not allow assigning or revoking/)).toBeInTheDocument();
  });
});
