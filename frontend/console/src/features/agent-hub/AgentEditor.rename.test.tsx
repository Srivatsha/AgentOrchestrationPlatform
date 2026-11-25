/**
 * File: AgentEditor.rename.test.tsx
 * Added 2026-11-20 (build-console-polish, owner redesign). The agent page's Name and Description fields and its Details card:
 * Name and Description are editable inputs (flat values for a read-only viewer), Save draft sends PATCH name and description first
 * and then the draft when its fields also changed (rename only saves just those and says a rename is immediate and not versioned),
 * Name is required (and at most 200 characters), a failed rename is reported with the draft's failure in one list, an archived agent
 * cannot be renamed, and the Details card shows the agent id (never changes), project, owner, the published version, how many
 * workflows use it (only once the where-used read has succeeded) and a link that opens the version history.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AGENT_ID, AGENT_SUMMARY, agentVersion, fakeAgentClient, fakeToolClient, renderHub } from '@/shared/test/agentHubFixtures';
import { AgentEditor } from './AgentEditor';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage];
const PUBLISHER = [...AUTHOR, PERMISSIONS.agentsPublish];

/** Mounts the editor on the sample agent (a published v1 and nothing else, so the draft fields start untouched). */
function mount(codes: readonly string[], over: Parameters<typeof fakeAgentClient>[0] = {}) {
  const agentClient = fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent: { ...AGENT_SUMMARY, draftVersionId: null }, versions: [agentVersion()] }), ...over });
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={vi.fn()} />, { codes, clients: { agentAuthoringClient: agentClient, toolCatalogClient: fakeToolClient() } });
  return agentClient;
}

describe('AgentEditor: name and description', () => {
  it('shows Name and Description as editable fields with the rename note, Name to the left of Model', async () => {
    mount(AUTHOR);
    const name = (await screen.findByLabelText('Name')) as HTMLInputElement;
    expect(name.value).toBe('Triage agent');
    expect((screen.getByLabelText('Description') as HTMLTextAreaElement).value).toBe('Sorts incoming tickets');
    expect(name).toHaveAccessibleDescription(/Renaming keeps the agent's ID, so workflows that use it are not affected/);
    const grid = name.closest('.grid') as HTMLElement;
    expect(Array.from(grid.children).indexOf(name.parentElement as HTMLElement)).toBeLessThan(Array.from(grid.children).indexOf(screen.getByLabelText('Model').parentElement as HTMLElement));
  });

  it('a viewer without agents.manage sees them as flat values, not fields', async () => {
    mount([PERMISSIONS.agentsView]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.queryByLabelText('Name')).toBeNull();
    expect(screen.queryByLabelText('Description')).toBeNull();
    const panel = within(screen.getByRole('tabpanel', { name: 'Basics section' }));
    expect(panel.getByText('Sorts incoming tickets')).toBeInTheDocument();
  });

  it('a rename alone calls PATCH with name and description, never the draft, and says it is immediate and not versioned', async () => {
    const client = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: '  Support triage  ' } });
    expect(screen.getByTestId('agent-info-line')).toHaveTextContent(/Renaming takes effect immediately and keeps the agent's ID/);
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.renameAgent).toHaveBeenCalledTimes(1));
    expect(client.renameAgent).toHaveBeenCalledWith(AGENT_ID, { name: 'Support triage', description: 'Sorts incoming tickets' });
    expect(client.saveAgentDraft).not.toHaveBeenCalled();
    expect(await screen.findByText(/Name and description saved\. A rename takes effect immediately and does not start a new version\./)).toBeInTheDocument();
  });

  it('a description change is sent too, and an emptied description is sent as an empty string', async () => {
    const client = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Description'), { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.renameAgent).toHaveBeenCalledWith(AGENT_ID, { name: 'Triage agent', description: '' }));
  });

  it('renames first, then saves the draft, when both changed', async () => {
    const order: string[] = [];
    const client = mount(AUTHOR, {
      renameAgent: vi.fn().mockImplementation(async () => {
        order.push('rename');
        return { agent: AGENT_SUMMARY, versions: [] };
      }),
      saveAgentDraft: vi.fn().mockImplementation(async () => {
        order.push('draft');
        return { agentVersionId: 'x' };
      }),
    });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'New name' } });
    fireEvent.change(screen.getByLabelText('Instructions'), { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(order).toEqual(['rename', 'draft']);
    expect(await screen.findByText(/Draft saved\. The name and description were saved too/)).toBeInTheDocument();
  });

  it('Name is required: a blank name is refused in the browser and nothing is sent', async () => {
    const client = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: '   ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByText('Name is required.')).toBeInTheDocument();
    expect(client.renameAgent).not.toHaveBeenCalled();
    expect(client.saveAgentDraft).not.toHaveBeenCalled();
  });

  it('a name over 200 characters is refused in the browser', async () => {
    const client = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'x'.repeat(201) } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByText('Name must be 200 characters or fewer.')).toBeInTheDocument();
    expect(client.renameAgent).not.toHaveBeenCalled();
  });

  it('a refused rename (409 archived) is shown as the server worded it and the draft is still saved', async () => {
    const client = mount(AUTHOR, { renameAgent: vi.fn().mockRejectedValue(new ApiError('This agent is archived, so it cannot be renamed.', 409, 'already-resolved')) });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'New name' } });
    fireEvent.change(screen.getByLabelText('Instructions'), { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(/Draft saved. This agent is archived, so it cannot be renamed./)).toBeInTheDocument();
  });

  it('both a refused rename and a refused draft are listed together', async () => {
    const client = mount(AUTHOR, {
      renameAgent: vi.fn().mockRejectedValue(new ApiError('The name is not accepted.', 400, 'validation')),
      saveAgentDraft: vi.fn().mockRejectedValue(new ApiError('The draft is not accepted.', 400, 'validation')),
    });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'New name' } });
    fireEvent.change(screen.getByLabelText('Instructions'), { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    const list = await screen.findByTestId('save-failures');
    expect(within(list).getAllByRole('listitem')).toHaveLength(2);
    expect(client.renameAgent).toHaveBeenCalled();
  });

  it('the primary button says Save changes for a rename alone and Save draft once a draft field changed', async () => {
    mount(AUTHOR);
    expect(await screen.findByRole('button', { name: 'Save draft' })).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'New name' } });
    const rename = screen.getByRole('button', { name: 'Save changes' });
    expect(rename).toBeEnabled();
    fireEvent.change(screen.getByLabelText('Instructions'), { target: { value: 'New instructions' } });
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Save changes' })).toBeNull();
  });

  it('rename saved but draft refused: says both, keeps the typed draft, and reloads the agent', async () => {
    const getAgentDetail = vi.fn().mockResolvedValue({ agent: { ...AGENT_SUMMARY, draftVersionId: null }, versions: [agentVersion()] });
    const client = mount(AUTHOR, { getAgentDetail, saveAgentDraft: vi.fn().mockRejectedValue(new ApiError('The draft clashes with another save.', 409, 'already-resolved')) });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'New name' } });
    fireEvent.change(screen.getByLabelText('Instructions'), { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Name and description saved. The draft clashes with another save.')).toBeInTheDocument();
    expect(client.renameAgent).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(getAgentDetail).toHaveBeenCalledTimes(2));
    expect((screen.getByLabelText('Instructions') as HTMLTextAreaElement).value).toBe('New instructions');
    expect(screen.getByRole('heading', { name: 'New name' })).toBeInTheDocument();
  });

  it('draft saved but rename refused: says both and reloads the agent', async () => {
    const getAgentDetail = vi.fn().mockResolvedValue({ agent: { ...AGENT_SUMMARY, draftVersionId: null }, versions: [agentVersion()] });
    mount(AUTHOR, { getAgentDetail, renameAgent: vi.fn().mockRejectedValue(new ApiError('That name is taken.', 409, 'already-resolved')) });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'New name' } });
    fireEvent.change(screen.getByLabelText('Instructions'), { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Draft saved. That name is taken.')).toBeInTheDocument();
    await waitFor(() => expect(getAgentDetail).toHaveBeenCalledTimes(2));
  });

  it('the Publish and Archive confirmations use the renamed name', async () => {
    mount(PUBLISHER, { getAgentDetail: vi.fn().mockResolvedValue({ agent: AGENT_SUMMARY, versions: [agentVersion(), agentVersion({ agentVersionId: 'dv', versionNumber: 2, status: 'Draft', publishedAt: null })] }) });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Renamed agent' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await screen.findByText(/Name and description saved./);
    fireEvent.click(screen.getByRole('button', { name: 'Archive agent' }));
    expect(within(screen.getByRole('dialog')).getByText('Renamed agent')).toBeInTheDocument();
  });

  it('an archived agent shows flat values and offers no rename', async () => {
    const base = await fakeAgentClient().getAgentDetail(AGENT_ID);
    mount(PUBLISHER, { getAgentDetail: vi.fn().mockResolvedValue({ agent: { ...base.agent, isArchived: true, archivedAt: '2026-11-10T00:00:00Z' }, versions: base.versions }) });
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.queryByLabelText('Name')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    expect(screen.getByTestId('status-chip')).toHaveTextContent('Archived');
  });
});

describe('AgentEditor: details card', () => {
  it('shows the agent id as code with "never changes", project, owner and the published version', async () => {
    mount(AUTHOR);
    const details = within(await screen.findByRole('complementary', { name: 'Details' }));
    expect(details.getByText(AGENT_ID).tagName).toBe('CODE');
    expect(details.getByText(/never changes/)).toBeInTheDocument();
    expect(details.getByText('Support')).toBeInTheDocument();
    expect(details.getByText('Alex Owner')).toBeInTheDocument();
    expect(details.getByText(/^v1 · /)).toBeInTheDocument();
    expect(details.getByRole('button', { name: 'Version history (1)' })).toBeInTheDocument();
  });

  it('omits the published version when nothing is published', async () => {
    mount(AUTHOR, { getAgentDetail: vi.fn().mockResolvedValue({ agent: { ...AGENT_SUMMARY, latestPublishedVersionId: null, latestPublishedVersionNumber: null }, versions: [agentVersion({ status: 'Draft', publishedAt: null })] }) });
    const details = within(await screen.findByRole('complementary', { name: 'Details' }));
    expect(details.queryByText('Published version')).toBeNull();
  });

  it('shows "Used by N workflows" from the where-used read, counting distinct workflows, and omits it when that read fails', async () => {
    const row = { workflowId: 'w1', workflowName: 'Intake', projectId: null, workflowVersionId: 'wv1', workflowVersionNumber: 1, workflowVersionStatus: 'Published', agentVersionId: 'av', agentVersionNumber: 1 };
    mount(AUTHOR, { getAgentUsage: vi.fn().mockResolvedValue([row, { ...row, workflowVersionId: 'wv2', workflowVersionNumber: 2 }, { ...row, workflowId: 'w2', workflowVersionId: 'wv3' }]) });
    const details = within(await screen.findByRole('complementary', { name: 'Details' }));
    expect(await details.findByText('2 workflows')).toBeInTheDocument();
  });

  it('omits "Used by" when the where-used read fails', async () => {
    mount(AUTHOR, { getAgentUsage: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) });
    const details = within(await screen.findByRole('complementary', { name: 'Details' }));
    await screen.findByText(/do not have permission to see where this is used/);
    expect(details.queryByText('Used by')).toBeNull();
  });

  it('the Version history link opens the collapsed history', async () => {
    mount(AUTHOR);
    const link = await screen.findByRole('button', { name: 'Version history (1)' });
    const details = screen.getByRole('region', { name: 'Version history' }).querySelector('details') as HTMLDetailsElement;
    expect(details.open).toBe(false);
    fireEvent.click(link);
    expect(details.open).toBe(true);
  });
});
