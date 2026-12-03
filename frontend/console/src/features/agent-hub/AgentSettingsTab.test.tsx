/**
 * File: AgentSettingsTab.test.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Tests the Agent Hub Settings tab with the client faked: a tenant administrator sees "How deep agents may call each other" with a 1 / 2 / 3
 * segmented control, its hint, the stored value pressed, and a click saves through the delegation route; a refusal keeps the old value; a non-admin sees no tab and no row and sends no settings request.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { TENANT_MAX, fakeAgentClient, renderHub } from '@/shared/test/agentHubFixtures';
import { AgentHubPage } from './AgentHubPage';
import { AgentSettingsTab } from './AgentSettingsTab';

const ADMIN = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage, PERMISSIONS.personasManage];
const VIEW = [PERMISSIONS.agentsView];

describe('AgentSettingsTab', () => {
  it('shows the depth row with the stored value pressed and the hint', async () => {
    const client = fakeAgentClient({ getToolCallSettings: vi.fn().mockResolvedValue({ ...TENANT_MAX, maxDelegationDepth: 2 }) });
    renderHub(<AgentSettingsTab />, { codes: ADMIN, clients: { agentAuthoringClient: client } });
    const row = await screen.findByTestId('delegation-depth-row');
    expect(row).toHaveTextContent('How deep agents may call each other');
    expect(row).toHaveTextContent('A lead calling an agent is 1 level. Maximum 3.');
    const group = within(row).getByRole('group', { name: 'How deep agents may call each other' });
    expect(within(group).getAllByRole('button').map((b) => [b.textContent, b.getAttribute('aria-pressed')])).toEqual([['1', 'false'], ['2', 'true'], ['3', 'false']]);
  });

  it('saves a new depth through the delegation route and shows the stored value', async () => {
    const client = fakeAgentClient({
      getToolCallSettings: vi.fn().mockResolvedValue({ ...TENANT_MAX, maxDelegationDepth: 3 }),
      setDelegationDepth: vi.fn().mockResolvedValue({ ...TENANT_MAX, maxDelegationDepth: 1 }),
    });
    renderHub(<AgentSettingsTab />, { codes: ADMIN, clients: { agentAuthoringClient: client } });
    fireEvent.click(await screen.findByRole('button', { name: '1' }));
    await waitFor(() => expect(client.setDelegationDepth).toHaveBeenCalledWith(1));
    await waitFor(() => expect(screen.getByRole('button', { name: '1' })).toHaveAttribute('aria-pressed', 'true'));
    expect(screen.getByRole('status')).toHaveTextContent('Saved.');
  });

  it('does not send the value already chosen, and keeps the old value when the server refuses', async () => {
    const client = fakeAgentClient({
      getToolCallSettings: vi.fn().mockResolvedValue({ ...TENANT_MAX, maxDelegationDepth: 3 }),
      setDelegationDepth: vi.fn().mockRejectedValue(new ApiError('no', 400, 'validation', 'DELEGATION_DEPTH_SETTING_INVALID')),
    });
    renderHub(<AgentSettingsTab />, { codes: ADMIN, clients: { agentAuthoringClient: client } });
    fireEvent.click(await screen.findByRole('button', { name: '3' }));
    expect(client.setDelegationDepth).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: '2' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Nothing was changed.');
    expect(screen.getByRole('button', { name: '3' })).toHaveAttribute('aria-pressed', 'true');
  });

  it('falls back to 3 when an older server does not send the setting', async () => {
    renderHub(<AgentSettingsTab />, { codes: ADMIN, clients: { agentAuthoringClient: fakeAgentClient() } });
    expect(await screen.findByRole('button', { name: '3' })).toHaveAttribute('aria-pressed', 'true');
  });

  it('is hidden for a non-admin: no tab, no row, and no settings request', async () => {
    const client = fakeAgentClient();
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=settings', clients: { agentAuthoringClient: client } });
    await screen.findByRole('table', { name: 'Agents' });
    expect(screen.queryByRole('tab', { name: 'Settings' })).not.toBeInTheDocument();
    expect(screen.queryByTestId('delegation-depth-row')).not.toBeInTheDocument();
    expect(client.getToolCallSettings).not.toHaveBeenCalled();
  });

  it('adds a Settings tab for a tenant administrator', async () => {
    renderHub(<AgentHubPage />, { codes: ADMIN, url: '/agent-hub?tab=settings', clients: { agentAuthoringClient: fakeAgentClient() } });
    expect(await screen.findByRole('tab', { name: 'Settings' })).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByTestId('delegation-depth-row')).toBeInTheDocument();
  });
});
