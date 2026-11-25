/**
 * File: ConnectorsHub.test.tsx
 * Added 2026-11-19 (build-connection-wizard). Tests of the connectors hub's navigation: "+ Add connection" opens the wizard held in the URL.
 * Updated 2026-11-25 (build-setup-getting-started): the hub lives on Configure > Connections. Its `connections` view has no section buttons;
 * its `advanced` view offers Definitions (the standalone screen, still reachable so legacy definitions keep working) and the Built-in catalog.
 * The Allowed hosts section is gone (a link to it falls back to the default section).
 */
import { fireEvent, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import '@/shared/test/connectionWizardFixtures';
import { ConnectorsHub } from './ConnectorsHub';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

describe('ConnectorsHub', () => {
  it('connections view shows the Connections list with no section buttons', async () => {
    renderFramework(<ConnectorsHub />, { codes: MANAGE });
    expect(await screen.findByRole('region', { name: 'Connections' })).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Connector sections' })).toBeNull();
  });

  it('advanced view lists Definitions and the Built-in catalog, opening on Definitions', async () => {
    renderFramework(<ConnectorsHub view="advanced" />, { codes: MANAGE });
    const group = await screen.findByRole('group', { name: 'Connector sections' });
    expect(Array.from(group.querySelectorAll('button')).map((b) => b.textContent)).toEqual(['Definitions', 'Built-in catalog']);
    expect(await screen.findByRole('region', { name: 'Connector definitions' })).toBeInTheDocument();
  });

  it('keeps the Built-in catalog reachable from Advanced', async () => {
    renderFramework(<ConnectorsHub view="advanced" />, { codes: MANAGE });
    fireEvent.click(await screen.findByRole('button', { name: 'Built-in catalog' }));
    expect(await screen.findByRole('region', { name: 'Connectors' })).toBeInTheDocument();
  });

  it('opens the wizard from + Add connection and leaves it with Cancel', async () => {
    renderFramework(<ConnectorsHub />, { codes: MANAGE, url: '/connections' });
    fireEvent.click(await screen.findByRole('button', { name: '+ Add connection' }));
    expect(await screen.findByTestId('connection-wizard')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('region', { name: 'Connections' })).toBeInTheDocument();
  });

  it('has no Allowed hosts section, even by link', async () => {
    renderFramework(<ConnectorsHub view="advanced" />, { codes: MANAGE, url: '/connections?tab=advanced&section=hosts' });
    await screen.findByRole('group', { name: 'Connector sections' });
    expect(screen.queryByRole('button', { name: 'Allowed hosts' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Allowed hosts' })).not.toBeInTheDocument();
  });
});
