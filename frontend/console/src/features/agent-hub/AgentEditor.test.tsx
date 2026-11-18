/**
 * File: AgentEditor.test.tsx
 * Added 2026-11-13 (build-library-console). Component tests for the agent editor with the client interfaces faked:
 * the working copy and history, the readable diff between two versions, permission gating of save, publish and
 * archive, the publish flow with the row version sent as the If-Match token, every refusal (409 changed since you
 * looked with Reload, the maker-checker 409, 428), client-side validation, and the caps block: the tenant maximum
 * hint is shown to a tenant administrator and, for everyone else, the settings client is never called.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AGENT_ID, AGENT_V2, TOOL_SUMMARY, TOOL_V1, TOOL_V2, agentVersion, fakeAgentClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { AgentEditor } from './AgentEditor';

const VIEW = PERMISSIONS.agentsView;
const AUTHOR = [VIEW, PERMISSIONS.agentsManage];
const PUBLISHER = [VIEW, PERMISSIONS.agentsManage, PERMISSIONS.agentsPublish];
const ADMIN = [...PUBLISHER, PERMISSIONS.personasManage];

/** Mounts the editor on the sample agent. */
function mount(codes: readonly string[], agentClient = fakeAgentClient(), toolClient = fakeToolClient()) {
  const onBack = vi.fn();
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={onBack} />, { codes, clients: { agentAuthoringClient: agentClient, toolCatalogClient: toolClient } });
  return { onBack, agentClient, toolClient };
}

describe('AgentEditor: reading', () => {
  it('shows owner, project, status, the draft as the working copy, and the version history', async () => {
    mount([VIEW]);
    expect(await screen.findByRole('heading', { name: 'Triage agent' })).toBeInTheDocument();
    expect(screen.getByText('Alex Owner')).toBeInTheDocument();
    expect(screen.getByText('Support')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Draft version 2' })).toBeInTheDocument();
    expect((screen.getByLabelText('Instructions') as HTMLTextAreaElement).value).toContain('Answer in French.');
    const history = screen.getByRole('table', { name: 'Versions of this agent' });
    expect(within(history).getAllByRole('row')).toHaveLength(3);
  });

  it('is read-only without agents.manage: disabled inputs, no Save, Publish or Archive, and a note', async () => {
    mount([VIEW]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.getByLabelText('Instructions')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Publish/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Archive agent' })).not.toBeInTheDocument();
    expect(screen.getByText(/needs permission to manage agents/)).toBeInTheDocument();
  });

  it('hides Publish without agents.publish but offers Save and Archive to an author', async () => {
    mount(AUTHOR);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.getByLabelText('Instructions')).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Publish/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Archive agent' })).toBeInTheDocument();
  });

  it('a publisher without agents.manage can publish the draft but not edit or save it', async () => {
    const { agentClient } = mount([VIEW, PERMISSIONS.agentsPublish]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.getByLabelText('Instructions')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    await waitFor(() => expect(agentClient.publishAgentVersion).toHaveBeenCalledWith(AGENT_V2, '00000000000000A2'));
  });

  it('shows a readable diff of the instructions and a field diff between two versions', async () => {
    const draft = agentVersion({ agentVersionId: AGENT_V2, versionNumber: 2, status: 'Draft', publishedAt: null, rowVersion: 'A2', systemInstructions: 'Be brief.\nAnswer in French.', modelAlias: 'high-accuracy', maxToolCallsPerResponse: 4, toolVersionIds: [TOOL_V2] });
    const client = fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent: (await fakeAgentClient().getAgentDetail(AGENT_ID)).agent, versions: [agentVersion(), draft] }) });
    const tools = fakeToolClient({ getToolVersion: vi.fn().mockImplementation(async (id: string) => toolVersion(id === TOOL_V2 ? { toolVersionId: TOOL_V2, versionNumber: 2, toolName: 'lookup_order' } : {})) });
    mount([VIEW], client, tools);
    const diff = await screen.findByLabelText('Instructions, version 1 to version 2');
    expect(within(diff).getByText('- Answer in English.')).toBeInTheDocument();
    expect(within(diff).getByText('+ Answer in French.')).toBeInTheDocument();
    expect(within(diff).getByText('Be brief.', { exact: false })).toBeInTheDocument();
    const fields = screen.getByRole('table', { name: 'Changed fields' });
    expect(within(fields).getByText('Model alias')).toBeInTheDocument();
    expect(within(fields).getByText('high-accuracy')).toBeInTheDocument();
    expect(within(fields).getByText('Tool calls per response')).toBeInTheDocument();
    await waitFor(() => expect(within(fields).getByText('added lookup_order v2')).toBeInTheDocument());
    expect(within(fields).getByText('removed lookup_order v1')).toBeInTheDocument();
  });
});

describe('AgentEditor: save and validate', () => {
  it('saves the draft with the edited content and the pinned tool versions', async () => {
    const { agentClient } = mount(AUTHOR);
    const box = await screen.findByLabelText('Instructions');
    fireEvent.change(box, { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(agentClient.saveAgentDraft).toHaveBeenCalledWith(AGENT_ID, {
      systemInstructions: 'New instructions',
      modelAlias: 'standard',
      maxIterations: 10,
      maxContextTokens: 8000,
      toolVersionIds: [TOOL_V1],
      maxToolCallsPerResponse: 8,
      maxToolCallsPerNode: 32,
    });
    expect(await screen.findByText('Draft saved.')).toBeInTheDocument();
  });

  it('refuses out-of-range caps in the browser and sends nothing', async () => {
    const { agentClient } = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Tool calls per response'), { target: { value: '99' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/from 1 to 64/)).toBeInTheDocument();
    expect(agentClient.saveAgentDraft).not.toHaveBeenCalled();
  });

  it('offers only Published, non-archived tools to add and pins the chosen version', async () => {
    const tools = fakeToolClient({
      listTools: vi.fn().mockResolvedValue([TOOL_SUMMARY, { ...TOOL_SUMMARY, toolId: 't9', name: 'send_mail', latestPublishedVersionId: TOOL_V2, latestPublishedVersionNumber: 4 }, { ...TOOL_SUMMARY, toolId: 't8', name: 'never_published', latestPublishedVersionId: null, latestPublishedVersionNumber: null }]),
    });
    const { agentClient } = mount(AUTHOR, fakeAgentClient(), tools);
    await screen.findByText('lookup_order v1');
    const select = screen.getByLabelText('Add a tool');
    const names = within(select).getAllByRole('option').map((o) => o.textContent);
    expect(names).toContain('send_mail v4');
    expect(names).not.toContain('never_published v1');
    expect(names.some((n) => n?.startsWith('lookup_order'))).toBe(false);
    fireEvent.change(select, { target: { value: TOOL_V2 } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalled());
    expect(agentClient.saveAgentDraft.mock.calls[0][1].toolVersionIds).toEqual([TOOL_V1, TOOL_V2]);
  });
});

describe('AgentEditor: publish', () => {
  it('publishes the saved draft after confirming, sending its row version', async () => {
    const { agentClient } = mount(PUBLISHER);
    const publish = await screen.findByRole('button', { name: 'Publish version 2' });
    expect(publish).toBeEnabled();
    fireEvent.click(publish);
    expect(agentClient.publishAgentVersion).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    await waitFor(() => expect(agentClient.publishAgentVersion).toHaveBeenCalledWith(AGENT_V2, '00000000000000A2'));
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
  });

  it('shows a non-blocking warning after a publish that returns READ_AND_WRITE_TOOLS_COMBINED', async () => {
    const agentClient = fakeAgentClient({ publishAgentVersion: vi.fn().mockResolvedValue({ warnings: [{ code: 'READ_AND_WRITE_TOOLS_COMBINED', message: 'server wording' }] }) });
    mount(PUBLISHER, agentClient);
    await confirmPublish();
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
    const warning = await screen.findByTestId('publish-warnings');
    expect(warning).toHaveTextContent('This agent can read connector data and also change data with another tool. Check that its instructions cannot be used to copy data out.');
    expect(screen.queryByText('Not done')).not.toBeInTheDocument();
  });

  it('shows no warning after a publish with none (204)', async () => {
    mount(PUBLISHER);
    await confirmPublish();
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
    expect(screen.queryByTestId('publish-warnings')).not.toBeInTheDocument();
  });

  it('shows the server wording for a warning code it does not know', async () => {
    mount(PUBLISHER, fakeAgentClient({ publishAgentVersion: vi.fn().mockResolvedValue({ warnings: [{ code: 'SOMETHING_NEW', message: 'Something new to check.' }] }) }));
    await confirmPublish();
    expect(await screen.findByText('Something new to check.')).toBeInTheDocument();
  });

  it('keeps Publish disabled while there are unsaved edits', async () => {
    mount(PUBLISHER);
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'edited' } });
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeDisabled();
    expect(screen.getByText(/Save your changes first/)).toBeInTheDocument();
  });

  /** Opens and confirms the publish dialog. */
  async function confirmPublish() {
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
  }

  it('409 changed since you looked: explains, offers Reload, and Reload reads the agent again', async () => {
    const agentClient = fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(new ApiError('The version changed after it was reviewed; reload it, review the current content, and publish again.', 409, 'already-resolved')) });
    mount(PUBLISHER, agentClient);
    await confirmPublish();
    expect(await screen.findByText(/changed since you looked at it, so nothing was published/)).toBeInTheDocument();
    const before = agentClient.getAgentDetail.mock.calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(agentClient.getAgentDetail.mock.calls.length).toBe(before + 1));
  });

  it('409 maker-checker: shows the server message and no Reload', async () => {
    const message = 'The author of this version cannot publish it: it pins a tool that writes or needs a credential scope, so a different person must publish it.';
    mount(PUBLISHER, fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(new ApiError(message, 409, 'already-resolved')) }));
    await confirmPublish();
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
  });

  it('428 explains that the version token was missing and offers Reload', async () => {
    mount(PUBLISHER, fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(new ApiError('Publishing requires an If-Match header', 428, 'unknown')) }));
    await confirmPublish();
    expect(await screen.findByText(/did not send the version it was showing/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });
});

describe('AgentEditor: archive', () => {
  it('asks in a danger dialog, then archives and goes back', async () => {
    const { agentClient, onBack } = mount(AUTHOR);
    fireEvent.click(await screen.findByRole('button', { name: 'Archive agent' }));
    expect(agentClient.archiveAgent).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(agentClient.archiveAgent).toHaveBeenCalledWith(AGENT_ID));
    await waitFor(() => expect(onBack).toHaveBeenCalled());
  });

  it('an archived agent is read-only with no Archive button', async () => {
    const base = await fakeAgentClient().getAgentDetail(AGENT_ID);
    const client = fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent: { ...base.agent, isArchived: true, archivedAt: '2026-11-10T00:00:00Z' }, versions: base.versions }) });
    mount(PUBLISHER, client);
    expect(await screen.findByText(/This agent is archived/)).toBeInTheDocument();
    expect(screen.getByLabelText('Instructions')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Archive agent' })).not.toBeInTheDocument();
  });
});

describe('AgentEditor: tenant maximum for the caps', () => {
  it('a non-administrator never calls the settings route and sees no tenant maximum', async () => {
    const { agentClient } = mount(PUBLISHER);
    await screen.findByRole('heading', { name: 'Triage agent' });
    await screen.findByText('lookup_order v1');
    expect(agentClient.getToolCallSettings).not.toHaveBeenCalled();
    expect(screen.queryByTestId('tenant-max-response')).not.toBeInTheDocument();
  });

  it('a tenant administrator sees the maximum next to both caps', async () => {
    const { agentClient } = mount(ADMIN);
    expect(await screen.findByTestId('tenant-max-response')).toHaveTextContent('Tenant maximum: 6');
    expect(screen.getByTestId('tenant-max-node')).toHaveTextContent('Tenant maximum: 40');
    expect(agentClient.getToolCallSettings).toHaveBeenCalledTimes(1);
  });

  it('a failed settings read for an administrator just hides the hint', async () => {
    mount(ADMIN, fakeAgentClient({ getToolCallSettings: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.queryByTestId('tenant-max-response')).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('AgentEditor: states', () => {
  it('shows an error with Retry for a failed agent read', async () => {
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockRejectedValue(new ApiError('agent broke', 500, 'unknown')) }));
    expect(await screen.findByText('agent broke')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });

  it('shows a permission note, without Retry, for a 403 on the agent read', async () => {
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    expect(await screen.findByText(/do not have permission to view this agent/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('a missing agent reads as not found', async () => {
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockRejectedValue(new ApiError('The requested item was not found.', 404, 'not-found')) }));
    expect(await screen.findByText('The requested item was not found.')).toBeInTheDocument();
  });
});
