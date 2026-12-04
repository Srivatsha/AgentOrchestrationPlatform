// File: AgentToolCallCaps.test.tsx
// Proves the read-only tool-call caps display: values for a pinned version, no inputs, older data
// without the fields, the tenant maximum lowering the effective value for an administrator, and the
// 403 path (a non-administrator) falling back to a plain sentence with no error alert.
// Updated 2026-11-13 (build-library-console): the settings route is admin-only, so only a tenant administrator
// (agents.manage and personas.manage) triggers the request; a non-administrator's client is never called.

import { render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import type { AgentCatalogVersion, AgentToolCallSettings, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AgentPinPicker } from './AgentPinPicker';
import { AgentToolCallCaps } from './AgentToolCallCaps';

const A = '11111111-1111-1111-1111-111111111111';
const V1 = '22222222-2222-2222-2222-222222222221';

const version: AgentCatalogVersion = {
  agentVersionId: V1, agentId: A, agentName: 'Triage', versionNumber: 1, status: 'Published', toolVersionIds: [],
  maxToolCallsPerResponse: 12, maxToolCallsPerNode: 40,
};

const settings = (r: number, n: number): AgentToolCallSettings => ({
  maxToolCallsPerResponse: r, maxToolCallsPerNode: n, isPlatformDefault: false,
  platformDefaultMaxToolCallsPerResponse: 8, platformDefaultMaxToolCallsPerNode: 32, updatedAt: null, updatedByUserId: null,
});

/** A client whose settings read is the given promise factory. */
function client(getToolCallSettings: IAgentCatalogClient['getToolCallSettings']): IAgentCatalogClient {
  return {
    listAgents: vi.fn().mockResolvedValue([{ agentId: A, projectId: null, name: 'Triage', description: null, latestPublishedVersionNumber: 1 }]),
    getAgent: vi.fn().mockResolvedValue({ agent: { agentId: A, projectId: null, name: 'Triage', description: null, latestPublishedVersionNumber: 1 }, versions: [version] }),
    getToolCallSettings,
    getVersionDelegates: vi.fn().mockResolvedValue([]),
  };
}

const ADMIN = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage, PERMISSIONS.personasManage];
const NON_ADMIN = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage];

/** Renders the caps display for a caller holding the given permission codes. */
function renderCaps(v: AgentCatalogVersion, c: IAgentCatalogClient, codes: readonly string[]) {
  return render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <AgentToolCallCaps version={v} agentCatalog={c} />
    </AuthContextTestHarness>,
  );
}

describe('AgentToolCallCaps', () => {
  it('does NOT call the settings route for a caller who is not a tenant administrator, and shows the version caps only', async () => {
    const getToolCallSettings = vi.fn().mockResolvedValue(settings(6, 100));
    renderCaps(version, client(getToolCallSettings), NON_ADMIN);
    expect(screen.getByTestId('agent-cap-response')).toHaveTextContent('12');
    await waitFor(() => expect(screen.getByTestId('agent-caps-note')).toHaveTextContent('A tenant administrator can see it'));
    expect(getToolCallSettings).not.toHaveBeenCalled();
    expect(screen.queryByTestId('agent-cap-response-effective')).not.toBeInTheDocument();
  });

  it('does NOT call the settings route for a caller with no permissions at all', async () => {
    const getToolCallSettings = vi.fn().mockResolvedValue(settings(6, 100));
    renderCaps(version, client(getToolCallSettings), []);
    await waitFor(() => expect(screen.getByTestId('agent-caps-note')).toHaveTextContent('A tenant administrator can see it'));
    expect(getToolCallSettings).not.toHaveBeenCalled();
  });

  it('shows both caps for the version and has no inputs', async () => {
    const { container } = renderCaps(version, client(() => Promise.reject(new ApiError('no', 403, 'forbidden'))), ADMIN);
    expect(screen.getByTestId('agent-cap-response')).toHaveTextContent('12');
    expect(screen.getByTestId('agent-cap-node')).toHaveTextContent('40');
    expect(container.querySelectorAll('input, select, textarea, button')).toHaveLength(0);
    await waitFor(() => expect(screen.getByTestId('agent-caps-note')).toHaveTextContent('tenant maximum can lower'));
  });

  it('handles a 403 on the settings read without an error alert', async () => {
    renderCaps(version, client(() => Promise.reject(new ApiError('no', 403, 'forbidden'))), ADMIN);
    await waitFor(() => expect(screen.getByTestId('agent-caps-note')).toHaveTextContent('A tenant administrator can see it'));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByTestId('agent-cap-response-effective')).not.toBeInTheDocument();
  });

  it('shows the lower tenant maximum as the allowed value', async () => {
    renderCaps(version, client(() => Promise.resolve(settings(6, 100))), ADMIN);
    expect(await screen.findByTestId('agent-cap-response-effective')).toHaveTextContent('6');
    expect(screen.queryByTestId('agent-cap-node-effective')).not.toBeInTheDocument();
    expect(screen.getByTestId('agent-caps-note')).toHaveTextContent('lower of');
  });

  it('says so when an older version has no caps', () => {
    const old = { ...version, maxToolCallsPerResponse: undefined, maxToolCallsPerNode: undefined };
    renderCaps(old, client(() => Promise.reject(new Error('x'))), ADMIN);
    expect(screen.getByTestId('agent-caps-missing')).toHaveTextContent('platform defaults');
    expect(screen.queryByTestId('agent-caps')).not.toBeInTheDocument();
  });

  it('appears in the inspector only for a pinned Published version', async () => {
    const c = client(() => Promise.reject(new ApiError('no', 403, 'forbidden')));
    const { rerender } = render(<AgentPinPicker node={{ nodeId: 'n1', nodeType: 'agent.invoke', properties: { AgentId: A } }} agentCatalog={c} onPropertyChange={() => {}} />);
    await screen.findByTestId('agent-picker-no-published').catch(() => undefined);
    expect(screen.queryByTestId('agent-caps')).not.toBeInTheDocument();
    rerender(<AgentPinPicker node={{ nodeId: 'n1', nodeType: 'agent.invoke', properties: { AgentId: A, AgentVersionId: V1 } }} agentCatalog={c} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('agent-cap-response')).toHaveTextContent('12');
  });
});
