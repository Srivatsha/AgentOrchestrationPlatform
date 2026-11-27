/**
 * File: ConnectionDetail.status.test.tsx
 * Added 2026-11-20 (build-console-polish). A connection's ONE status line and its sticky actions: the wording for every state
 * (active only, saved draft waiting for a second person, unsaved edits, not active yet, archived, view only), the version history
 * collapsed by default, no leftover "Next draft (copy of revision N)" text, and each unavailable action giving its reason.
 */
import { fireEvent, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, fakeConnectionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { connectionStatus } from './connectionStatus';
import { ConnectionDetail } from './ConnectionDetail';

const PUBLISH = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];

describe('connectionStatus wording', () => {
  const base = { active: null, draft: null, dirty: false, archived: false, canEdit: true, owned: false };

  it('covers every state in plain words', () => {
    expect(connectionStatus({ ...base, active: 1 }).text).toBe('Active v1 · in use by tools · your changes become v2 when you save');
    expect(connectionStatus({ ...base, active: 1, dirty: true }).text).toBe('Active v1 · unsaved changes become v2 when you save');
    expect(connectionStatus({ ...base, active: 1, draft: 2 })).toEqual({ tone: 'info', text: 'Draft v2 saved · v1 stays in use until a second person activates it' });
    expect(connectionStatus({ ...base, active: 1, draft: 2, owned: true }).text).toBe('Draft v2 saved · v1 stays in use until a second person approves it');
    expect(connectionStatus({ ...base, active: 1, draft: 2, dirty: true }).text).toBe('Draft v2 · unsaved changes');
    expect(connectionStatus({ ...base, draft: 1 })).toEqual({ tone: 'warning', text: 'Not active yet · draft v1 is waiting for a second person to activate it' });
    expect(connectionStatus(base).text).toMatch(/^Not active yet/);
    expect(connectionStatus({ ...base, active: 3, canEdit: false }).text).toBe('Active v3 · in use by tools · view only');
    expect(connectionStatus({ ...base, active: 3, archived: true }).tone).toBe('neutral');
  });

  it('never uses the word revision on the main surface', () => {
    const texts = [base, { ...base, active: 1 }, { ...base, active: 1, draft: 2 }, { ...base, draft: 1 }].map((i) => connectionStatus(i).text).join(' ');
    expect(texts).not.toMatch(/revision|manifest|definition/i);
  });
});

describe('ConnectionDetail status line and sticky actions', () => {
  /** Mounts the connection page with a client. */
  function mount(client = fakeConnectionsClient(), codes: readonly string[] = PUBLISH) {
    renderFramework(<ConnectionDetail connectionId={CONNECTION.connectionId} onBack={vi.fn()} />, { codes, clients: { connectionsClient: client } });
  }

  it('active v1 with a saved draft v2: one line says a second person must activate it, and the actions explain themselves', async () => {
    mount();
    expect(await screen.findByText('Draft v2 saved · v1 stays in use until a second person activates it')).toBeInTheDocument();
    const save = screen.getByRole('button', { name: 'Save draft' });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('No changes to save');
    expect(screen.getByRole('button', { name: 'Activate version 2' })).toBeEnabled();
    expect(screen.queryByText(/Next draft \(copy of revision/)).toBeNull();
    expect(screen.queryByText(/Draft revision/)).toBeNull();
  });

  it('active only: the line says what saving will make, and Activate says there is nothing to activate', async () => {
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: CONNECTION, revisions: [CONNECTION_DETAIL.revisions[1]] }) }));
    expect(await screen.findByText('Active v1 · in use by tools · your changes become v2 when you save')).toBeInTheDocument();
    const activate = screen.getByRole('button', { name: 'Activate' });
    expect(activate).toBeDisabled();
    expect(activate).toHaveAccessibleDescription(/Nothing to activate yet/);
  });

  it('an edit makes the line say unsaved changes and enables Save draft', async () => {
    mount();
    const cap = (await screen.findByLabelText('Max records per call (1 to 1,000)')) as HTMLInputElement;
    fireEvent.change(cap, { target: { value: '321' } });
    expect(await screen.findByTestId('connection-info-line')).toHaveTextContent('Draft v2 · unsaved changes');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Activate version 2' })).toBeDisabled();
  });

  it('shows the version history as a plain History tab, not a collapsible', async () => {
    mount();
    await screen.findByText(/Draft v2 saved/);
    expect(screen.queryByRole('region', { name: 'Revisions' })).toBeNull();
    fireEvent.click(screen.getByRole('tab', { name: 'History' }));
    const region = screen.getByRole('region', { name: 'Revisions' });
    expect(region.querySelector('details')).toBeNull();
    expect(region).toHaveTextContent('Version history');
  });
});
