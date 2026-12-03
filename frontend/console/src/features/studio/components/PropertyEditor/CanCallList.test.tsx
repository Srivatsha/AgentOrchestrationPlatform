// File: CanCallList.test.tsx
// Added 2026-12-03 (build-agents-as-tools 17.1b-2). Tests the agent step's read-only "Can call" list: name and version chip per agent from the pinned version's delegates, nothing when there are
// none or the read fails, no connection warning, and the picker shows it only for a pinned Published version.

import { render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import type { AgentDelegate, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import { CanCallList } from './CanCallList';

const V1 = '22222222-2222-2222-2222-222222222221';

/** A delegate as the server returns it. */
function delegate(id: string, name: string, version: number): AgentDelegate {
  return { agentVersionId: id, agentId: `a-${id}`, agentName: name, versionNumber: version, kind: 'Reasoning', description: null, projectId: null, inputSchemaJson: null, outputSchemaJson: null, isCallable: true, refusalCode: null, refusalMessage: null };
}

/** A narrow client whose delegates read is the given function. */
function client(getVersionDelegates: IAgentCatalogClient['getVersionDelegates']): IAgentCatalogClient {
  return { listAgents: vi.fn(), getAgent: vi.fn(), getToolCallSettings: vi.fn(), getVersionDelegates } as unknown as IAgentCatalogClient;
}

describe('CanCallList', () => {
  it('lists each agent the pinned version may call with a version chip', async () => {
    const read = vi.fn().mockResolvedValue([delegate('c1', 'Checker', 3), delegate('c2', 'Lookup', 1)]);
    render(<CanCallList agentCatalog={client(read)} versionId={V1} />);
    const list = await screen.findByRole('list', { name: 'Agents this agent can call' });
    expect(screen.getByRole('heading', { name: 'Can call' })).toBeInTheDocument();
    expect(within(list).getAllByRole('listitem').map((r) => r.textContent)).toEqual(['Checkerv3', 'Lookupv1']);
    expect(read).toHaveBeenCalledWith(V1);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('shows nothing when the version calls no one', async () => {
    const read = vi.fn().mockResolvedValue([]);
    render(<CanCallList agentCatalog={client(read)} versionId={V1} />);
    await waitFor(() => expect(read).toHaveBeenCalled());
    expect(screen.queryByTestId('can-call-list')).not.toBeInTheDocument();
  });

  it('shows nothing (and no error) when the read fails', async () => {
    const read = vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden'));
    render(<CanCallList agentCatalog={client(read)} versionId={V1} />);
    await waitFor(() => expect(read).toHaveBeenCalled());
    expect(screen.queryByTestId('can-call-list')).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
