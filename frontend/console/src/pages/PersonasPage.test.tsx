/**
 * File: PersonasPage.test.tsx
 * Added 2026-11-08 (build-console-design-system). Component test for the Personas page with the
 * `IPersonaClient` faked: the page header and actions render, and the revoke dialog's submit is the
 * solid danger button while the assign dialog's submit stays primary.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { PersonasPage } from './PersonasPage';
import { ClientProvider } from '../clients/ClientProvider';
import type { IPersonaClient } from '../api/IPersonaClient';

/** Renders the page over a fake client with one persona. */
function renderPage() {
  const personaClient = {
    listPersonas: vi.fn(async () => [{ roleId: 'r1', name: 'Admin', permissionCodes: ['runs.view'] }]),
    listAssigned: vi.fn(),
    assign: vi.fn(),
    revoke: vi.fn(),
  } as unknown as IPersonaClient;
  render(
    <ClientProvider clients={{ personaClient }}>
      <PersonasPage />
    </ClientProvider>,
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
