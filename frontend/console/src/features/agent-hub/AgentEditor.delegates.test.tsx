/**
 * File: AgentEditor.delegates.test.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Tests the "Agents this agent may call" section inside the agent editor's Tools tab with the client interfaces faked: it shows the draft's pins,
 * Save draft never sends `delegateVersionIds` (so a save cannot wipe pins), a published version shows the list read-only, the note takes the tenant's depth for an administrator, and a brand-new
 * agent's first draft carries the kind chosen on New agent (`?kind=`) while later saves of an existing agent carry none.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { AgentDelegate } from '@/shared/api/IAgentCatalogClient';
import { AGENT_ID, AGENT_SUMMARY, AGENT_V1, AGENT_V2, TENANT_MAX, agentVersion, fakeAgentClient, renderHub } from '@/shared/test/agentHubFixtures';
import { capabilityClients } from '@/shared/test/capabilityFixtures';
import { AgentEditor } from './AgentEditor';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage];
const ADMIN = [...AUTHOR, PERMISSIONS.personasManage];

const PIN: AgentDelegate = { agentVersionId: 'c1', agentId: 'a-c1', agentName: 'Checker', versionNumber: 3, kind: 'Reasoning', description: null, projectId: null, inputSchemaJson: '{"properties":{"invoice":{}}}', outputSchemaJson: '{"properties":{"ok":{}}}', isCallable: true, refusalCode: null, refusalMessage: null };

/** An agent with published v1 and draft v2 (the default fixture) whose delegates read returns the pin. */
function client(over = {}) {
  return fakeAgentClient({ getVersionDelegates: vi.fn().mockResolvedValue([PIN]), ...over });
}

/** Mounts the editor. */
function mount(agentClient: ReturnType<typeof fakeAgentClient>, codes: readonly string[] = AUTHOR, url = '/agent-hub') {
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={vi.fn()} />, { codes, url, clients: capabilityClients({ agentAuthoringClient: agentClient }) });
}

/** Opens the Tools tab. */
function openTools() {
  fireEvent.click(screen.getByRole('tab', { name: /^Tools/ }));
}

describe('AgentEditor: agents this agent may call', () => {
  it('shows the pinned agents of the draft on the Tools tab, read from the working version', async () => {
    const agentClient = client();
    mount(agentClient);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTools();
    const row = await screen.findByTestId('pinned-agent');
    expect(within(row).getByText('Checker')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: '+ Add an agent' })).toBeInTheDocument();
    expect(agentClient.getVersionDelegates).toHaveBeenCalledWith(AGENT_V2);
  });

  it('Save draft never sends delegateVersionIds, so it cannot wipe the pins', async () => {
    const agentClient = client();
    mount(agentClient);
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    const body = agentClient.saveAgentDraft.mock.calls[0][1] as Record<string, unknown>;
    expect(body).not.toHaveProperty('delegateVersionIds');
    expect(body).not.toHaveProperty('kind');
  });

  it('shows a published version read-only (no Add, no Remove) when there is no draft', async () => {
    const published = agentVersion();
    const agentClient = client({ getAgentDetail: vi.fn().mockResolvedValue({ agent: AGENT_SUMMARY, versions: [published] }) });
    mount(agentClient);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTools();
    await screen.findByTestId('pinned-agent');
    expect(screen.queryByRole('button', { name: '+ Add an agent' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove Checker' })).not.toBeInTheDocument();
    expect(agentClient.getVersionDelegates).toHaveBeenCalledWith(AGENT_V1);
  });

  it('puts the tenant depth in the note for an administrator', async () => {
    const agentClient = client({ getToolCallSettings: vi.fn().mockResolvedValue({ ...TENANT_MAX, maxDelegationDepth: 2 }) });
    mount(agentClient, ADMIN);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTools();
    expect(await screen.findByText("Shares this step's limits · at most 2 levels deep")).toBeInTheDocument();
  });

  it('sends the kind chosen on New agent with the first draft of a brand-new agent', async () => {
    const empty = fakeAgentClient({
      getAgentDetail: vi.fn().mockResolvedValue({ agent: { ...AGENT_SUMMARY, latestVersionNumber: null, draftVersionId: null, latestPublishedVersionId: null, latestPublishedVersionNumber: null }, versions: [] }),
    });
    mount(empty, AUTHOR, '/agent-hub?agent=x&kind=Reasoning');
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Be helpful.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(empty.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(empty.saveAgentDraft.mock.calls[0][1]).toMatchObject({ kind: 'Reasoning' });
    expect(empty.saveAgentDraft.mock.calls[0][1]).not.toHaveProperty('delegateVersionIds');
  });
});
