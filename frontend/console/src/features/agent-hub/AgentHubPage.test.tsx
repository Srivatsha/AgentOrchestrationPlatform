/**
 * File: AgentHubPage.test.tsx
 * Added 2026-11-13 (build-library-console). Component tests for the Agent Hub page with the narrow client
 * interfaces faked (never the network): the four tabs held in the URL, the loading, empty, error and 403 state of
 * the Agents, Tools, Connectors and Node types tabs (the last two read the operations catalog and the server node
 * type descriptors, updated 2026-11-14 for build-connector-operations-catalog), the columns each table shows (tools have no
 * Owner column), "Where used" including its 404 and 403 handling, and which controls each permission reveals.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AgentHubPage } from './AgentHubPage';
import { AGENT_SUMMARY, TOOL_SUMMARY, fakeAgentClient, fakeConnectorClient, fakeNodeTypeClient, fakeOperationsClient, fakeToolClient, renderHub } from '@/shared/test/agentHubFixtures';

const VIEW = [PERMISSIONS.agentsView];
const FORBIDDEN = () => Promise.reject(new ApiError('no', 403, 'forbidden'));

describe('AgentHubPage tabs', () => {
  it('shows the five tabs, in order, and the page header links to the Agent Hub help page', () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient(), toolCatalogClient: fakeToolClient(), connectorCatalogClient: fakeConnectorClient() } });
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Agents', 'Templates', 'Tools', 'Connectors', 'Node types']);
    expect(screen.getByRole('heading', { level: 1, name: 'Agent Hub' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Help for this page' })).toHaveAttribute('href', '/help/agent-hub');
    expect(screen.queryByRole('tab', { name: /knowledge/i })).not.toBeInTheDocument();
  });

  it('opens the tab named in the URL', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=connectors', clients: { connectorOperationsClient: fakeOperationsClient() } });
    expect(await screen.findByRole('button', { name: 'Open Generic HTTP/REST API' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Connectors' })).toHaveAttribute('aria-selected', 'true');
  });
});

describe('Agents tab', () => {
  it('shows loading, then a dense table with name, project, owner, latest version, status and where used', async () => {
    let resolve!: (v: unknown) => void;
    const client = fakeAgentClient({ listAgentSummariesPage: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) });
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
    expect(screen.getByText('Loading agents…')).toBeInTheDocument();
    resolve({ items: [AGENT_SUMMARY], totalCount: 1 });
    const table = await screen.findByRole('table', { name: 'Agents' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Name', 'Project', 'Owner', 'Latest version', 'Status', 'Where used']);
    const row = within(table).getByRole('row', { name: /Triage agent/ });
    expect(within(row).getByText('Support')).toBeInTheDocument();
    expect(within(row).getByText('Alex Owner')).toBeInTheDocument();
    expect(within(row).getByText('v1 (v2 draft)')).toBeInTheDocument();
    expect(within(row).getByText('Published')).toBeInTheDocument();
  });

  it('shows an empty state', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient({ listAgentSummariesPage: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }) }) } });
    expect(await screen.findByText('No agents yet')).toBeInTheDocument();
  });

  it('shows an error with Retry that reloads', async () => {
    const listAgentSummariesPage = vi.fn().mockRejectedValueOnce(new ApiError('boom', 500, 'unknown')).mockResolvedValue({ items: [AGENT_SUMMARY], totalCount: 1 });
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient({ listAgentSummariesPage }) } });
    expect(await screen.findByText('boom')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByRole('table', { name: 'Agents' })).toBeInTheDocument();
  });

  it('shows a permission note for a 403, with no Retry', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient({ listAgentSummariesPage: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view agents/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('hides New agent without agents.manage and shows it with it', async () => {
    const clients = { agentAuthoringClient: fakeAgentClient() };
    const { unmount } = renderHub(<AgentHubPage />, { codes: VIEW, clients });
    await screen.findByRole('table', { name: 'Agents' });
    expect(screen.queryByRole('button', { name: 'New agent' })).not.toBeInTheDocument();
    unmount();
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.agentsManage], clients });
    expect(await screen.findByRole('button', { name: 'New agent' })).toBeInTheDocument();
  });

  it('creates an agent and opens it in the editor', async () => {
    const client = fakeAgentClient();
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.agentsManage], clients: { agentAuthoringClient: client, toolCatalogClient: fakeToolClient() } });
    fireEvent.click(await screen.findByRole('button', { name: 'New agent' }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'Billing agent' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create agent' }));
    await waitFor(() => expect(client.createAgent).toHaveBeenCalledWith({ projectId: null, name: 'Billing agent', description: null }));
    // The opened agent is its own page: a breadcrumb that links back, and none of the hub chrome (page header, hub tabs, old back link).
    const crumbs = await screen.findByRole('navigation', { name: 'Breadcrumb' });
    const back = within(crumbs).getByRole('link', { name: 'Agents' });
    expect(back.className).toContain('hover:underline');
    expect(within(crumbs).getByRole('link', { name: 'Agent Hub' })).toBeInTheDocument();
    expect(screen.queryByRole('tablist', { name: 'Agent Hub sections' })).toBeNull();
    expect(screen.queryByRole('heading', { level: 1, name: 'Agent Hub' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Back to agents' })).toBeNull();
    expect(await screen.findByRole('tablist', { name: 'Agent sections' })).toBeInTheDocument();
  });

  it('the hub tabs are attached underline tabs on the list page', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient(), toolCatalogClient: fakeToolClient() } });
    expect(screen.getByRole('tablist', { name: 'Agent Hub sections' })).toHaveAttribute('data-variant', 'underline');
    await screen.findByRole('heading', { level: 1, name: 'Agent Hub' });
  });

  it('Where used lists the workflows that pin the agent', async () => {
    const client = fakeAgentClient({
      getAgentUsage: vi.fn().mockResolvedValue([{ workflowId: 'w1', workflowName: 'Order flow', projectId: null, workflowVersionId: 'wv1', workflowVersionNumber: 3, workflowVersionStatus: 'Published', agentVersionId: 'x', agentVersionNumber: 1 }]),
    });
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
    fireEvent.click(await screen.findByRole('button', { name: 'Where Triage agent is used' }));
    const dialog = screen.getByRole('dialog');
    expect(await within(dialog).findByRole('link', { name: 'Order flow' })).toHaveAttribute('href', '/workflow-studio?workflowId=w1');
    expect(within(dialog).getByText('v3 (Published)')).toBeInTheDocument();
  });

  it('Where used shows "This list may be incomplete." only when the server says truncated', async () => {
    const row = { workflowId: 'w1', workflowName: 'Order flow', projectId: null, workflowVersionId: 'wv1', workflowVersionNumber: 3, workflowVersionStatus: 'Published', agentVersionId: 'x', agentVersionNumber: 1 };
    const truncatedRows = Object.assign([row], { truncated: true });
    const falseRows = Object.assign([row], { truncated: false });
    for (const [rows, expected] of [[truncatedRows, true], [falseRows, false], [[row], false]] as const) {
      const client = fakeAgentClient({ getAgentUsage: vi.fn().mockResolvedValue(rows) });
      const { unmount } = renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
      fireEvent.click(await screen.findByRole('button', { name: 'Where Triage agent is used' }));
      const dialog = screen.getByRole('dialog');
      await within(dialog).findByRole('link', { name: 'Order flow' });
      if (expected) expect(within(dialog).getByText('This list may be incomplete.')).toBeInTheDocument();
      else expect(within(dialog).queryByText('This list may be incomplete.')).not.toBeInTheDocument();
      unmount();
    }
  });

  it('Where used says so plainly for a 404 and for a 403', async () => {
    for (const [status, kind, text] of [[404, 'not-found', /not found, or you cannot reach it/], [403, 'forbidden', /do not have permission to see where this is used/]] as const) {
      const client = fakeAgentClient({ getAgentUsage: vi.fn().mockRejectedValue(new ApiError('x', status, kind)) });
      const { unmount } = renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
      fireEvent.click(await screen.findByRole('button', { name: 'Where Triage agent is used' }));
      expect(await within(screen.getByRole('dialog')).findByText(text)).toBeInTheDocument();
      unmount();
    }
  });
});

describe('Tools tab', () => {
  const url = '/agent-hub?tab=tools';

  it('shows a table with project, latest version and status but no Owner column', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient() } });
    const table = await screen.findByRole('table', { name: 'Tools' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Name', 'Project', 'Latest version', 'Status', 'Where used']);
  });

  it('shows loading, empty, error and 403 states', async () => {
    let resolve!: (v: unknown) => void;
    const slow = fakeToolClient({ listToolsPage: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) });
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: slow } });
    expect(screen.getByText('Loading tools…')).toBeInTheDocument();
    resolve({ items: [], totalCount: 0 });
    expect(await screen.findByText('No tools yet')).toBeInTheDocument();
    first.unmount();

    const failing = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient({ listToolsPage: vi.fn().mockRejectedValue(new ApiError('tools broke', 500, 'unknown')) }) } });
    expect(await screen.findByText('tools broke')).toBeInTheDocument();
    failing.unmount();

    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient({ listToolsPage: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view tools/)).toBeInTheDocument();
  });

  it('hides Show archived and the archive buttons without tools.archive, and never asks for archived tools', async () => {
    const client = fakeToolClient();
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.toolsManage, PERMISSIONS.toolsPublish], url, clients: { toolCatalogClient: client } });
    await screen.findByRole('table', { name: 'Tools' });
    expect(screen.queryByLabelText('Show archived')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /archive/i })).not.toBeInTheDocument();
    expect(client.listToolsPage).toHaveBeenCalledWith({ projectId: null, includeArchived: false }, 1, 25);
  });

  it('with tools.archive: Show archived reloads with includeArchived, an archived tool offers Unarchive, and Archive asks to confirm', async () => {
    const archived = { ...TOOL_SUMMARY, toolId: 't2', name: 'old_tool', isArchived: true, archivedAt: '2026-11-10T00:00:00Z' };
    const client = fakeToolClient({
      listToolsPage: vi.fn().mockImplementation(async (o: { includeArchived?: boolean }) => (o?.includeArchived ? { items: [TOOL_SUMMARY, archived], totalCount: 2 } : { items: [TOOL_SUMMARY], totalCount: 1 })),
    });
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.toolsArchive], url, clients: { toolCatalogClient: client } });
    await screen.findByRole('table', { name: 'Tools' });
    expect(screen.queryByText('old_tool')).not.toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Show archived'));
    expect(await screen.findByText('old_tool')).toBeInTheDocument();
    expect(client.listToolsPage).toHaveBeenLastCalledWith({ projectId: null, includeArchived: true }, 1, 25);

    fireEvent.click(screen.getByRole('button', { name: 'Unarchive old_tool' }));
    await waitFor(() => expect(client.unarchiveTool).toHaveBeenCalledWith('t2'));

    fireEvent.click(await screen.findByRole('button', { name: 'Archive lookup_order' }));
    const dialog = screen.getByRole('dialog');
    expect(client.archiveTool).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(client.archiveTool).toHaveBeenCalledWith(TOOL_SUMMARY.toolId));
  });

  it('Where used for a tool lists agent versions, and a 404 is explained', async () => {
    const used = fakeToolClient({ getToolUsage: vi.fn().mockResolvedValue([{ agentId: 'a1', agentName: 'Triage agent', agentProjectId: null, agentVersionId: 'av', agentVersionNumber: 2, agentVersionStatus: 'Published', toolVersionId: 'tv', toolVersionNumber: 1 }]) });
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: used } });
    fireEvent.click(await screen.findByRole('button', { name: 'Where lookup_order is used' }));
    expect(await within(screen.getByRole('dialog')).findByRole('link', { name: 'Triage agent' })).toBeInTheDocument();
    first.unmount();
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient({ getToolUsage: vi.fn().mockRejectedValue(new ApiError('x', 404, 'not-found')) }) } });
    fireEvent.click(await screen.findByRole('button', { name: 'Where lookup_order is used' }));
    expect(await within(screen.getByRole('dialog')).findByText(/not found, or you cannot reach it/)).toBeInTheDocument();
  });
});

describe('Connectors tab', () => {
  const url = '/agent-hub?tab=connectors';

  it('lists connectors with available and planned operation counts and their platform features', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient() } });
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
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=connectors&connector=BrowserAutomation&cat=Browser+session', clients: { connectorOperationsClient: fakeOperationsClient() } });
    expect(await screen.findByTestId('operation-inject_javascript')).toBeInTheDocument();
    expect(screen.queryByTestId('operation-click')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Browser session/ })).toHaveAttribute('aria-pressed', 'true');
  });

  it('opens a connector into its operations and returns, holding the connector in the URL', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient() } });
    fireEvent.click(await screen.findByRole('button', { name: 'Open Browser Automation' }));
    expect(await screen.findByRole('heading', { level: 2, name: 'Browser Automation' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Back to connectors' }));
    expect(await screen.findByRole('table', { name: 'Registered connectors' })).toBeInTheDocument();
  });

  it('shows loading, empty, error and 403 states', async () => {
    let resolve!: (v: unknown) => void;
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient({ listConnectorSummaries: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) }) } });
    expect(screen.getByText('Loading connectors…')).toBeInTheDocument();
    resolve([]);
    expect(await screen.findByText('No connectors registered')).toBeInTheDocument();
    first.unmount();
    const failing = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient({ listConnectorSummaries: vi.fn().mockRejectedValue(new ApiError('catalog down', 500, 'unknown')) }) } });
    expect(await screen.findByText('catalog down')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
    failing.unmount();
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorOperationsClient: fakeOperationsClient({ listConnectorSummaries: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view connectors/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });
});

describe('Node types tab', () => {
  it('lists the server node types read-only, with a link to the developer guide', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=node-types' });
    const table = await screen.findByRole('table', { name: 'Node types' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Type', 'Display name', 'Category', 'Description', 'Retry', 'Details']);
    expect(within(table).getByText('agent.invoke')).toBeInTheDocument();
    expect(within(table).getByText('toolkit.http')).toBeInTheDocument();
    const decision = within(table).getByTestId('node-type-decision');
    expect(within(decision).getAllByText('Decision')).toHaveLength(2);
    expect(within(decision).getByText('No')).toBeInTheDocument();
    expect(within(screen.getByTestId('node-type-toolkit.http')).getByText('Yes')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Read the developer guide' })).toHaveAttribute('href', '/help/extending-node-types-and-connectors');
  });

  it('reads through the narrow node type client, not the Studio registry', async () => {
    const client = fakeNodeTypeClient();
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=node-types', clients: { nodeTypeReferenceClient: client } });
    await screen.findByRole('table', { name: 'Node types' });
    expect(client.listNodeTypes).toHaveBeenCalledTimes(1);
  });

  it('shows category chips with counts, filters by category and holds the filter in the URL', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=node-types&cat=control' });
    const group = await screen.findByRole('group', { name: 'Filter node types by category' });
    expect(within(group).getAllByRole('button').map((b) => b.textContent)).toEqual(['All15', 'Action8', 'Decision1', 'Human1', 'Control5']);
    expect(within(group).getByRole('button', { name: /^Control/ })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByTestId('node-type-terminal')).toBeInTheDocument();
    expect(screen.queryByTestId('node-type-toolkit.http')).not.toBeInTheDocument();
    fireEvent.click(within(group).getByRole('button', { name: /^Action/ }));
    expect(await screen.findByTestId('node-type-toolkit.http')).toBeInTheDocument();
    expect(screen.queryByTestId('node-type-terminal')).not.toBeInTheDocument();
  });

  it('opens the named type in the Details drawer and returns focus to its button', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=node-types' });
    const button = await screen.findByRole('button', { name: 'Details for Agent' });
    button.focus();
    fireEvent.click(button);
    const drawer = await screen.findByRole('dialog', { name: 'Agent details' });
    const article = within(drawer).getByRole('article', { name: 'Agent node type' });
    for (const name of ['Properties', 'Outputs', 'Retry and failure', 'Limits', 'Example']) expect(within(article).getByRole('region', { name })).toBeInTheDocument();
    expect(within(drawer).getByTestId('node-example-agent.invoke')).toBeInTheDocument();
    fireEvent.click(within(drawer).getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(button).toHaveFocus();
  });

  it('searches with the category, says so when nothing matches, and Clear filters resets', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=node-types&cat=control&q=zzzz' });
    expect(await screen.findByText('No node types match')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(await screen.findByTestId('node-type-toolkit.http')).toBeInTheDocument();
    expect(screen.getByLabelText('Search node types')).toHaveValue('');
  });

  it('shows loading, empty, error and 403 states', async () => {
    const url = '/agent-hub?tab=node-types';
    let resolve!: (v: unknown) => void;
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { nodeTypeReferenceClient: fakeNodeTypeClient({ listNodeTypes: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) }) } });
    expect(screen.getByText('Loading node types…')).toBeInTheDocument();
    resolve([]);
    expect(await screen.findByText('No node types')).toBeInTheDocument();
    first.unmount();
    const failing = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { nodeTypeReferenceClient: fakeNodeTypeClient({ listNodeTypes: vi.fn().mockRejectedValue(new ApiError('descriptors down', 500, 'unknown')) }) } });
    expect(await screen.findByText('descriptors down')).toBeInTheDocument();
    failing.unmount();
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { nodeTypeReferenceClient: fakeNodeTypeClient({ listNodeTypes: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view node types/)).toBeInTheDocument();
  });
});

describe('Agent Hub header band (polish part 3)', () => {
  it('puts the tabs and the active tab primary action in the header band, with no purpose line under the tabs', async () => {
    renderHub(<AgentHubPage />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.agentsManage], clients: { agentAuthoringClient: fakeAgentClient(), toolCatalogClient: fakeToolClient() } });
    const band = screen.getByRole('banner');
    expect(within(band).getByRole('tablist', { name: 'Agent Hub sections' })).toBeInTheDocument();
    expect(within(band).getByRole('button', { name: /New agent/ })).toBeInTheDocument();
    expect(screen.queryByText(/A workflow pins one exact Published version/)).not.toBeInTheDocument();
    fireEvent.click(within(band).getByRole('button', { name: /New agent/ }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
  });

  it('shows no create button in the band for a viewer', () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient(), toolCatalogClient: fakeToolClient() } });
    expect(within(screen.getByRole('banner')).queryByRole('button', { name: /New agent/ })).not.toBeInTheDocument();
  });
});
