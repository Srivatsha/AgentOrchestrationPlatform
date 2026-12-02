/**
 * File: AgentEditor.capabilities.test.tsx
 * Added 2026-12-02 (build-capabilities-17d). Tests the agent page's single Tools tab (connections and single tools in one list) end to end with the client interfaces faked:
 * the declared capabilities travel with every Save draft (the server REPLACES a draft's declarations on save, so leaving them out would clear them),
 * removing the last one sends an empty list, an agent that never had any sends none (unchanged behaviour), a refused capability opens the tab with
 * the problem under its row, and Replace changes only the draft in the page: the tool comes off and the capability goes in only
 * when the person saves the draft, and nothing is ever published.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AGENT_ID, AGENT_SUMMARY, AGENT_V2, TOOL_V1, agentVersion, fakeAgentClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { CONN_BROWSER, CONN_SQL, capabilityClients, declared } from '@/shared/test/capabilityFixtures';
import { AgentEditor } from './AgentEditor';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage];
const PUBLISHER = [...AUTHOR, PERMISSIONS.agentsPublish];

/** Opens a tab by the start of its name. */
function openTab(name: string) {
  fireEvent.click(screen.getByRole('tab', { name: new RegExp('^' + name) }));
}

/** An agent whose draft v2 declares the given capabilities. */
function clientWith(capabilities: ReturnType<typeof declared>[] | undefined, over = {}) {
  const published = agentVersion();
  const draft = agentVersion({ agentVersionId: AGENT_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, rowVersion: '00000000000000A2', capabilities });
  return fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent: AGENT_SUMMARY, versions: [published, draft] }), ...over });
}

/** Mounts the editor with the capability clients and the given tool client. */
function mount(agentClient: ReturnType<typeof fakeAgentClient>, toolClient = fakeToolClient(), codes: readonly string[] = AUTHOR) {
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={vi.fn()} />, { codes, clients: capabilityClients({ agentAuthoringClient: agentClient, toolCatalogClient: toolClient }) });
  return { agentClient, toolClient };
}

describe('AgentEditor: capabilities tab', () => {
  it('has ONE Tools tab whose count is connections plus single tools, and shows the declared connections from the version', async () => {
    mount(clientWith([declared(), declared({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'] })]));
    await screen.findByRole('heading', { name: 'Triage agent' });
    // Two declared connections plus the one pinned single tool (lookup_order v1).
    expect(screen.getByRole('tab', { name: /^Tools/ })).toHaveTextContent('3');
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Basics', 'Instructions', 'Input and output', 'Tools3', 'Limits', 'Advanced']);
    expect(screen.queryByRole('tab', { name: /Capabilities/ })).not.toBeInTheDocument();
    openTab('Tools');
    const list = await screen.findByTestId('tools-list');
    expect(within(list).getByText('Browser')).toBeInTheDocument();
    expect(within(list).getByText('Calculate')).toBeInTheDocument();
    expect(within(list).getByText(/lookup_order v1/)).toBeInTheDocument();
    expect(list).toHaveTextContent('single tool');
  });

  it('sends the declared capabilities with every save, even when only the instructions changed (a save without them would clear them)', async () => {
    const { agentClient } = mount(clientWith([declared({ allowedOperations: ['navigate', 'click'] })]));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(agentClient.saveAgentDraft.mock.calls[0][1]).toMatchObject({ systemInstructions: 'Changed.', capabilities: [{ capabilityKey: 'webby', connectionId: CONN_BROWSER, allowedOperations: ['navigate', 'click'], secureTextAssetName: null }] });
  });

  it('strips the server-set requiresChecker flag before saving', async () => {
    const { agentClient } = mount(clientWith([{ ...declared(), requiresChecker: true }]));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalled());
    expect(agentClient.saveAgentDraft.mock.calls[0][1].capabilities?.[0]).not.toHaveProperty('requiresChecker');
  });

  it('sends an empty list when the last capability is removed, so the server clears it', async () => {
    const { agentClient } = mount(clientWith([declared()]));
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Browser' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(agentClient.saveAgentDraft.mock.calls[0][1].capabilities).toEqual([]);
  });

  it('sends no capabilities member for an agent that never had any', async () => {
    const { agentClient } = mount(clientWith(undefined));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalled());
    expect(agentClient.saveAgentDraft.mock.calls[0][1]).not.toHaveProperty('capabilities');
  });

  it('adds a capability on the tab and saves it with the draft', async () => {
    const { agentClient } = mount(clientWith(undefined));
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    fireEvent.click(await screen.findByRole('button', { name: 'Add' }));
    fireEvent.click(await screen.findByRole('button', { name: /A connection/ }));
    fireEvent.change(await screen.findByLabelText(/^Connection/), { target: { value: CONN_BROWSER } });
    fireEvent.click(within(screen.getByRole('dialog', { name: 'Add a connection' })).getByRole('button', { name: 'Add' }));
    expect(agentClient.saveAgentDraft).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(agentClient.saveAgentDraft.mock.calls[0][1].capabilities).toEqual([{ capabilityKey: 'webby', connectionId: CONN_BROWSER, allowedOperations: ['navigate', 'read_text'], secureTextAssetName: null }]);
  });

  it('opens the Tools tab and lists the problem under its row when the server refuses a connection', async () => {
    const refused = new ApiError('The request is invalid.', 400, 'validation', 'CAPABILITY_CONNECTION_INACTIVE');
    refused.errors = [{ code: 'CAPABILITY_CONNECTION_INACTIVE', path: 'capabilities[0].connectionId', message: 'server words' }];
    const { agentClient } = mount(clientWith([declared()], { saveAgentDraft: vi.fn().mockRejectedValue(refused) }));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/A connection was not accepted, so nothing was saved/)).toBeInTheDocument();
    expect(await screen.findByTestId('capability-errors-webby')).toHaveTextContent('Connection: That connection is archived or not approved yet');
    expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1);
  });

  it('is read-only without agents.manage', async () => {
    mount(clientWith([declared()]), fakeToolClient(), [PERMISSIONS.agentsView]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    await screen.findByTestId('tools-list');
    expect(screen.queryByRole('button', { name: 'Add' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove Browser' })).not.toBeInTheDocument();
  });
});

describe('AgentEditor: Replace with a connection changes the draft only', () => {
  /** A tool client whose pinned tool runs against the SQL connection. */
  const sqlToolClient = () => fakeToolClient({ getToolVersion: vi.fn().mockResolvedValue(toolVersion({ toolVersionId: TOOL_V1, connectionId: CONN_SQL, definitionOperationKey: 'read_table', isDefinitionBacked: true })) });

  it('keeps the tool and saves nothing until Save draft, never publishes, and removes the tool on save', async () => {
    const { agentClient } = mount(clientWith(undefined), sqlToolClient(), [...PUBLISHER]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    fireEvent.click(await screen.findByRole('button', { name: 'Replace lookup_order v1 with a connection' }));
    const dialog = await screen.findByRole('dialog', { name: 'Replace with a connection' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Replace' }));

    // The working copy changed: capability in, tool out. Nothing was sent anywhere.
    expect(await screen.findByTestId('tools-list')).toHaveTextContent('DemoLab ERP');
    expect(screen.queryByRole('button', { name: /^Replace lookup_order/ })).not.toBeInTheDocument();
    expect(agentClient.saveAgentDraft).not.toHaveBeenCalled();
    expect(agentClient.publishAgentVersion).not.toHaveBeenCalled();
    expect(screen.getByTestId('status-chip')).toHaveTextContent('unsaved changes');

    // Saving the draft keeps both changes, still without publishing.
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    const saved = agentClient.saveAgentDraft.mock.calls[0][1];
    expect(saved.toolVersionIds).toEqual([]);
    expect(saved.capabilities).toEqual([{ capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe', 'read_table'], secureTextAssetName: null }]);
    expect(agentClient.publishAgentVersion).not.toHaveBeenCalled();
  });

  it('puts nothing in the draft when the dialog is cancelled', async () => {
    const { agentClient } = mount(clientWith(undefined), sqlToolClient());
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    fireEvent.click(await screen.findByRole('button', { name: 'Replace lookup_order v1 with a connection' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(agentClient.saveAgentDraft).not.toHaveBeenCalled();
    expect(agentClient.publishAgentVersion).not.toHaveBeenCalled();
  });
});
