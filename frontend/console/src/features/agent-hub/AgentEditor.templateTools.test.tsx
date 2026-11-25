/**
 * File: AgentEditor.templateTools.test.tsx
 * Added 2026-11-25 (build-starter-agents phase 2, revision 2). Component tests, with the client interfaces faked, for the agent editor's handling of the tools a
 * template use intended for the agent: a publish refused with TOOLS_NOT_PUBLISHED or TOOLS_NOT_IN_DRAFT shows the server's message and each tool as a link to
 * the tool; intended tools that are Published but missing from the draft are pre-selected with a "save to keep them" note and are sent when the draft is saved;
 * an agent with no intended tools is not touched.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AGENT_ID, TOOL_V1, TOOL_V2, fakeAgentClient, fakeToolClient, renderHub } from '@/shared/test/agentHubFixtures';
import { AgentEditor } from './AgentEditor';

const PUBLISHER = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage, PERMISSIONS.agentsPublish];
const OTHER_TOOL = '55555555-5555-5555-5555-555555555555';

/** Mounts the editor on the sample agent, optionally with intended tools on the detail. */
async function mount(client = fakeAgentClient(), intendedTools?: unknown[]) {
  if (intendedTools) {
    const base = await client.getAgentDetail(AGENT_ID);
    client.getAgentDetail.mockResolvedValue({ ...base, intendedTools });
  }
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={vi.fn()} />, { codes: PUBLISHER, clients: { agentAuthoringClient: client, toolCatalogClient: fakeToolClient() } });
  return client;
}

describe('AgentEditor: template tools', () => {
  it('a publish refused with TOOLS_NOT_PUBLISHED shows the server message and links each tool', async () => {
    const error = new ApiError('2 tools are still Draft and would not be included: publish them first (Agent Hub › Tools), then publish the agent.', 409, 'already-resolved', 'TOOLS_NOT_PUBLISHED');
    error.tools = [
      { toolId: 'tool-1', name: 'read_orders' },
      { toolId: 'tool-2', name: 'read_vendors' },
    ];
    await mount(fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(error) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    expect(await screen.findByText(/2 tools are still Draft and would not be included/)).toBeInTheDocument();
    const links = within(screen.getByTestId('failure-tools'));
    expect(links.getByRole('link', { name: 'read_orders' })).toHaveAttribute('href', '/agent-hub?tab=tools&tool=tool-1');
    expect(links.getByRole('link', { name: 'read_vendors' })).toHaveAttribute('href', '/agent-hub?tab=tools&tool=tool-2');
    expect(screen.queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
  });

  it('pre-selects the template\'s Published tools missing from the draft, says to save, and sends them on save', async () => {
    const client = await mount(fakeAgentClient(), [{ toolId: OTHER_TOOL, name: 'read_orders', latestStatus: 'Published', latestPublishedVersionId: TOOL_V2 }]);
    expect(await screen.findByText(/Added the template's published tools: save to keep them\./)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect((client.saveAgentDraft.mock.calls[0][1] as { toolVersionIds: string[] }).toolVersionIds).toEqual([TOOL_V1, TOOL_V2]);
  });

  it('does not add a tool that is still Draft, and shows no note for an agent with no intended tools', async () => {
    await mount(fakeAgentClient(), [{ toolId: OTHER_TOOL, name: 'read_orders', latestStatus: 'Draft', latestPublishedVersionId: null }]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.queryByText(/Added the template's published tools/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled();
  });

  it('does not add an intended tool the draft already pins (same tool, any version)', async () => {
    // The fixture's pinned tool version resolves to tool id 3333...; naming that tool as intended must not add its newer version again.
    await mount(fakeAgentClient(), [{ toolId: '33333333-3333-3333-3333-333333333333', name: 'lookup_order', latestStatus: 'Published', latestPublishedVersionId: TOOL_V2 }]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled());
    expect(screen.queryByText(/Added the template's published tools/)).not.toBeInTheDocument();
  });
});
