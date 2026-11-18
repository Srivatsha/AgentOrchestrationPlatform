/**
 * File: ToolsTab.test.tsx
 * Added 2026-11-15 (build-connector-operations-catalog, owner change). Component test for the Tools tab's "Changes data"
 * badge: it appears beside a tool whose latest version has the Write side effect, and not beside a read-only one.
 * The narrow tool client is faked; nothing touches the network.
 */
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { TOOL_ID, TOOL_SUMMARY, TOOL_V1, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { ToolsTab } from './ToolsTab';

const OTHER_ID = '55555555-5555-5555-5555-555555555555';

/** Mounts the tab with two tools: `lookup_order` (read only) and `update_order` (Write). */
function mount() {
  const reader = { ...TOOL_SUMMARY, toolId: TOOL_ID, name: 'lookup_order' };
  const writer = { ...TOOL_SUMMARY, toolId: OTHER_ID, name: 'update_order' };
  const client = fakeToolClient({
    listToolsPage: vi.fn().mockResolvedValue({ items: [reader, writer], totalCount: 2 }),
    getTool: vi.fn().mockImplementation(async (id: string) =>
      id === OTHER_ID
        ? { tool: writer, versions: [toolVersion({ toolVersionId: TOOL_V1, toolId: OTHER_ID, sideEffect: 'Write' })] }
        : { tool: reader, versions: [toolVersion({ sideEffect: 'ReadOnly' })] },
    ),
  });
  renderHub(<ToolsTab projectId={null} onOpen={() => {}} />, { codes: [PERMISSIONS.agentsView], clients: { toolCatalogClient: client } });
}

describe('ToolsTab: Changes data badge', () => {
  it('marks a Write tool and leaves a read-only tool unmarked', async () => {
    mount();
    const writerRow = (await screen.findByRole('button', { name: 'update_order' })).closest('tr') as HTMLElement;
    const readerRow = (await screen.findByRole('button', { name: 'lookup_order' })).closest('tr') as HTMLElement;
    await waitFor(() => expect(within(writerRow).getByText('Changes data')).toBeInTheDocument());
    expect(within(readerRow).queryByText('Changes data')).not.toBeInTheDocument();
  });
});
