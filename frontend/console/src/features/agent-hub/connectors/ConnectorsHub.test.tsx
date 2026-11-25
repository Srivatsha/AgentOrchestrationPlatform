/**
 * File: ConnectorsHub.test.tsx
 * Added 2026-11-19 (build-connection-wizard). Tests of the Connectors tab's navigation after the wizard: Connections is
 * listed first, the standalone Definitions screen is an "Advanced" link (still reachable, so legacy definitions keep
 * working), "+ Add connection" opens the wizard held in the URL. The Allowed hosts section is gone (a link to it falls back to the catalog).
 */
import { fireEvent, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import '@/shared/test/connectionWizardFixtures';
import { ConnectorsHub } from './ConnectorsHub';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

describe('ConnectorsHub', () => {
  it('lists Connections first and offers Definitions only as an Advanced link', async () => {
    renderFramework(<ConnectorsHub />, { codes: MANAGE });
    const group = await screen.findByRole('group', { name: 'Connector sections' });
    const names = Array.from(group.querySelectorAll('button')).map((b) => b.textContent);
    expect(names).toEqual(['Connections', 'Built-in catalog', 'Advanced: Definitions']);
  });

  it('keeps the Definitions screen reachable', async () => {
    renderFramework(<ConnectorsHub />, { codes: MANAGE });
    fireEvent.click(await screen.findByRole('button', { name: 'Advanced: Definitions' }));
    expect(await screen.findByRole('region', { name: 'Connector definitions' })).toBeInTheDocument();
  });

  it('opens the wizard from + Add connection and leaves it with Cancel', async () => {
    renderFramework(<ConnectorsHub />, { codes: MANAGE, url: '/agent-hub?section=connections' });
    fireEvent.click(await screen.findByRole('button', { name: '+ Add connection' }));
    expect(await screen.findByTestId('connection-wizard')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('region', { name: 'Connections' })).toBeInTheDocument();
  });

  it('has no Allowed hosts section, even by link', async () => {
    renderFramework(<ConnectorsHub />, { codes: MANAGE, url: '/agent-hub?section=hosts' });
    await screen.findByRole('group', { name: 'Connector sections' });
    expect(screen.queryByRole('button', { name: 'Allowed hosts' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Allowed hosts' })).not.toBeInTheDocument();
  });
});
