/**
 * File: ConnectionsPage.catalog.test.tsx
 * Added 2026-11-25 (build-setup-getting-started). The built-in connector catalog moved from Agent Hub's Connectors tab to Configure > Connections >
 * Advanced > Built-in catalog; these are the former Agent Hub tests, pointed at the new page. Also checks the page's tabs and header.
 */
import { fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ConnectionsPage } from './ConnectionsPage';
import { fakeOperationsClient, renderHub } from '@/shared/test/agentHubFixtures';

const VIEW = [PERMISSIONS.agentsView];
const FORBIDDEN = () => Promise.reject(new ApiError('no', 403, 'forbidden'));

describe('ConnectionsPage', () => {
  it('has Connections and Advanced tabs under a Connections heading, with its help link', async () => {
    renderHub(<ConnectionsPage />, { codes: VIEW, url: '/connections' });
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Connections', 'Advanced']);
    expect(screen.getByRole('heading', { level: 1, name: 'Connections' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Help for this page' })).toHaveAttribute('href', '/help/connections');
    expect(await screen.findByRole('region', { name: 'Connections' })).toBeInTheDocument();
  });

  it('shows Add connection in the header only with connectors.manage', async () => {
    const first = renderHub(<ConnectionsPage />, { codes: VIEW, url: '/connections' });
    await screen.findByRole('region', { name: 'Connections' });
    expect(screen.queryByRole('button', { name: 'Add connection' })).toBeNull();
    first.unmount();
    renderHub(<ConnectionsPage />, { codes: [...VIEW, PERMISSIONS.connectorsManage], url: '/connections' });
    expect(await screen.findByRole('button', { name: 'Add connection' })).toBeInTheDocument();
  });

  it('Advanced offers Definitions and the Built-in catalog, and no Connections section', async () => {
    renderHub(<ConnectionsPage />, { codes: VIEW, url: '/connections?tab=advanced', clients: { connectorOperationsClient: fakeOperationsClient() } });
    const group = await screen.findByRole('group', { name: 'Connector sections' });
    expect(Array.from(group.querySelectorAll('button')).map((b) => b.textContent)).toEqual(['Definitions', 'Built-in catalog']);
    expect(screen.queryByRole('region', { name: 'Connections' })).toBeNull();
  });
});

describe('Built-in catalog (Advanced)', () => {
  const url = '/connections?tab=advanced&section=catalog';

  it('lists connectors with available and planned operation counts and their platform features', async () => {
    renderHub(<ConnectionsPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient() } });
    const table = await screen.findByRole('table', { name: 'Registered connectors' });
    const http = within(table).getByRole('button', { name: 'Open Generic HTTP/REST API' }).closest('tr') as HTMLElement;
    expect(within(http).getByText('Builtin')).toBeInTheDocument();
    expect(within(http).getByText('1 available')).toBeInTheDocument();
    expect(within(http).getByText('0 planned')).toBeInTheDocument();
    const browser = within(table).getByText('BrowserAutomation').closest('tr') as HTMLElement;
    expect(within(browser).getByText('Browser')).toBeInTheDocument();
    expect(within(browser).getByText('Migration')).toBeInTheDocument();
    expect(within(browser).getByText('0 available')).toBeInTheDocument();
    expect(within(browser).getByText('3 planned')).toBeInTheDocument();
    expect(within(browser).getByText('None can run yet')).toBeInTheDocument();
    expect(within(browser).getByText('FileUpload, ScreenRecording, Screenshot')).toBeInTheDocument();
  });

  it('opens a connector at the filters named in the URL', async () => {
    renderHub(<ConnectionsPage />, { codes: VIEW, url: '/connections?tab=advanced&section=catalog&connector=BrowserAutomation&cat=Browser+session', clients: { connectorOperationsClient: fakeOperationsClient() } });
    expect(await screen.findByTestId('operation-inject_javascript')).toBeInTheDocument();
    expect(screen.queryByTestId('operation-click')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Browser session/ })).toHaveAttribute('aria-pressed', 'true');
  });

  it('opens a connector into its operations and returns, holding the connector in the URL', async () => {
    renderHub(<ConnectionsPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient() } });
    fireEvent.click(await screen.findByRole('button', { name: 'Open Browser Automation' }));
    expect(await screen.findByRole('heading', { level: 2, name: 'Browser Automation' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Back to connectors' }));
    expect(await screen.findByRole('table', { name: 'Registered connectors' })).toBeInTheDocument();
  });

  it('shows loading, empty, error and 403 states', async () => {
    let resolve!: (v: unknown) => void;
    const first = renderHub(<ConnectionsPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient({ listConnectorSummaries: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) }) } });
    expect(screen.getByText('Loading connectors…')).toBeInTheDocument();
    resolve([]);
    expect(await screen.findByText('No connectors registered')).toBeInTheDocument();
    first.unmount();
    const failing = renderHub(<ConnectionsPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient({ listConnectorSummaries: vi.fn().mockRejectedValue(new ApiError('catalog down', 500, 'unknown')) }) } });
    expect(await screen.findByText('catalog down')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
    failing.unmount();
    renderHub(<ConnectionsPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient({ listConnectorSummaries: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view connectors/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });
});
