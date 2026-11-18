/**
 * File: UsagePanels.test.tsx
 * Proves the agent where-used row shows the project beside the workflow name, so same-named
 * workflows in different projects stay distinguishable. The agent client is faked; no network.
 */
import { screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { fakeAgentClient, renderHub } from '@/shared/test/agentHubFixtures';
import { AgentUsagePanel } from './UsagePanels';

describe('AgentUsagePanel', () => {
  it('shows the project name beside the workflow', async () => {
    const row = { workflowId: 'w1', workflowName: 'Order flow', projectId: 'p1', projectName: 'Claims', workflowVersionId: 'wv1', workflowVersionNumber: 3, workflowVersionStatus: 'Published', agentVersionId: 'x', agentVersionNumber: 1 };
    const client = fakeAgentClient({ getAgentUsage: vi.fn().mockResolvedValue([row]) });
    renderHub(<AgentUsagePanel agentId="a-1" />, { clients: { agentAuthoringClient: client } });
    const link = await screen.findByRole('link', { name: 'Order flow' });
    expect(within(link.closest('tr') as HTMLElement).getByTestId('workflow-project')).toHaveTextContent('Claims');
  });
});
