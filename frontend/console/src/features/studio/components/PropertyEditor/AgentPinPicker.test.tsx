// File: AgentPinPicker.test.tsx
// Proves the agent/version picker against a mocked IAgentCatalogClient: loading, empty, error and 403
// states; only Published versions selectable and "latest" never offered; choosing an agent clears the
// pinned version; a pin that is Draft or missing from the catalog is called out; and the property
// editor renders it for agent.invoke through the schema's picker hint.

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import type { AgentCatalogDetail, AgentCatalogSummary, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import { agentInvokeNodeType } from '../../domain/nodeTypes/agentInvokeNodeType';
import type { GraphNode } from '../../domain/types';
import { AgentPinPicker } from './AgentPinPicker';
import { NodePropertyEditor } from './NodePropertyEditor';

const A = '11111111-1111-1111-1111-111111111111';
const V1 = '22222222-2222-2222-2222-222222222221';
const V2 = '22222222-2222-2222-2222-222222222222';

const detail: AgentCatalogDetail = {
  agent: { agentId: A, projectId: null, name: 'Triage', description: null, latestPublishedVersionNumber: 1 },
  versions: [
    { agentVersionId: V1, agentId: A, agentName: 'Triage', versionNumber: 1, status: 'Published', toolVersionIds: [] },
    { agentVersionId: V2, agentId: A, agentName: 'Triage', versionNumber: 2, status: 'Draft', toolVersionIds: [] },
  ],
};

/** A client whose reads resolve to the fixture unless overridden. */
function client(overrides: Partial<IAgentCatalogClient> = {}): IAgentCatalogClient {
  return {
    listAgents: vi.fn().mockResolvedValue([detail.agent]),
    getAgent: vi.fn().mockResolvedValue(detail),
    getToolCallSettings: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')),
    getVersionDelegates: vi.fn().mockResolvedValue([]),
    ...overrides,
  };
}

/** An agent.invoke node with the given pin. */
function nodeWith(properties: Record<string, string> = {}): GraphNode {
  return { nodeId: 'n1', nodeType: 'agent.invoke', properties };
}

describe('AgentPinPicker', () => {
  it('shows a loading state, then the empty message', async () => {
    let resolve!: (v: AgentCatalogSummary[]) => void;
    const slow = client({ listAgents: vi.fn().mockReturnValue(new Promise<AgentCatalogSummary[]>((r) => (resolve = r))) });
    render(<AgentPinPicker node={nodeWith()} agentCatalog={slow} onPropertyChange={() => {}} />);
    expect(screen.getAllByRole('status').some((el) => el.textContent === 'Loading agents…')).toBe(true);
    resolve([]);
    await waitFor(() => expect(screen.getByTestId('agent-picker-empty')).toBeInTheDocument());
  });

  it('says there is nothing to pin when the catalog is empty', async () => {
    render(<AgentPinPicker node={nodeWith()} agentCatalog={client({ listAgents: vi.fn().mockResolvedValue([]) })} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('agent-picker-empty')).toHaveTextContent('nothing to pin');
  });

  it('shows an error with Retry, and Retry reloads', async () => {
    const listAgents = vi.fn().mockRejectedValueOnce(new ApiError('boom', 500, 'unknown')).mockResolvedValue([detail.agent]);
    render(<AgentPinPicker node={nodeWith()} agentCatalog={client({ listAgents })} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('agent-picker-error')).toHaveTextContent('could not be read');
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(screen.queryByTestId('agent-picker-error')).not.toBeInTheDocument());
    expect(listAgents).toHaveBeenCalledTimes(2);
  });

  it('explains a 403 as a missing agents.view permission, with no Retry', async () => {
    const listAgents = vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden'));
    render(<AgentPinPicker node={nodeWith()} agentCatalog={client({ listAgents })} onPropertyChange={() => {}} />);
    const alert = await screen.findByTestId('agent-picker-error');
    expect(alert).toHaveTextContent('agents.view');
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('lists versions with number and status, disables Draft, and never offers latest', async () => {
    render(<AgentPinPicker node={nodeWith({ AgentId: A })} agentCatalog={client()} onPropertyChange={() => {}} />);
    const published = await screen.findByRole('option', { name: 'v1 - Published' });
    const draft = screen.getByRole('option', { name: 'v2 - Draft (not selectable)' });
    expect(published).not.toBeDisabled();
    expect(draft).toBeDisabled();
    expect(screen.queryByRole('option', { name: /latest/i })).not.toBeInTheDocument();
  });

  it('choosing an agent sets AgentId and clears the pinned version; choosing a version sets AgentVersionId', async () => {
    const onChange = vi.fn();
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: V1 })} agentCatalog={client()} onPropertyChange={onChange} />);
    await screen.findByRole('option', { name: 'v1 - Published' });
    fireEvent.change(screen.getByLabelText(/^Agent \*/), { target: { value: '' } });
    expect(onChange).toHaveBeenNthCalledWith(1, 'AgentId', '');
    expect(onChange).toHaveBeenNthCalledWith(2, 'AgentVersionId', '');
    fireEvent.change(screen.getByLabelText(/Agent version/), { target: { value: V1 } });
    expect(onChange).toHaveBeenLastCalledWith('AgentVersionId', V1);
  });

  it('confirms a Published pin', async () => {
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: V1 })} agentCatalog={client()} onPropertyChange={() => {}} />);
    await waitFor(() => expect(screen.getByTestId('agent-pin-status')).toHaveTextContent('Triage v1 (Published)'));
  });

  it('flags a Draft pin', async () => {
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: V2 })} agentCatalog={client()} onPropertyChange={() => {}} />);
    await waitFor(() => expect(screen.getByTestId('agent-pin-status')).toHaveTextContent('not Published'));
  });

  it('flags a pin missing from the catalog', async () => {
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: '99999999-9999-9999-9999-999999999999' })} agentCatalog={client()} onPropertyChange={() => {}} />);
    await waitFor(() => expect(screen.getByTestId('agent-pin-status')).toHaveTextContent('not found'));
  });

  it('treats a 404 agent as not found rather than an error', async () => {
    const getAgent = vi.fn().mockRejectedValue(new ApiError('gone', 404, 'not-found'));
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: V1 })} agentCatalog={client({ getAgent })} onPropertyChange={() => {}} />);
    await waitFor(() => expect(screen.getByTestId('agent-pin-status')).toHaveTextContent('not found'));
    expect(screen.queryByTestId('agent-picker-error')).not.toBeInTheDocument();
  });

  it('is rendered by the property editor for agent.invoke, once, from the schema picker hint', async () => {
    render(
      <NodePropertyEditor
        node={nodeWith()}
        definition={agentInvokeNodeType}
        isStart={false}
        agentCatalog={client()}
        onPropertyChange={() => {}}
        onDisplayNameChange={() => {}}
        onSetAsStart={() => {}}
        onDelete={() => {}}
      />,
    );
    expect(await screen.findAllByTestId('agent-pin-picker')).toHaveLength(1);
    expect(screen.getByLabelText(/Task input/)).toBeInTheDocument();
  });

  it('shows a notice, and a Switch button, when a newer Published version exists than the pinned one; the pin does not move by itself', async () => {
    const V3 = '22222222-2222-2222-2222-222222222223';
    const newer: AgentCatalogDetail = {
      ...detail,
      versions: [...detail.versions, { agentVersionId: V3, agentId: A, agentName: 'Triage', versionNumber: 3, status: 'Published', toolVersionIds: [] }],
    };
    const onChange = vi.fn();
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: V1 })} agentCatalog={client({ getAgent: vi.fn().mockResolvedValue(newer) })} onPropertyChange={onChange} />);
    const notice = await screen.findByTestId('agent-newer-version');
    expect(notice).toHaveTextContent('A newer version, v3, is published');
    expect(notice).toHaveTextContent('stays on v1');
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Switch to v3' }));
    expect(onChange).toHaveBeenCalledWith('AgentVersionId', V3);
  });

  it('shows no newer-version notice when the pin is the newest Published version, or when a newer one is only a Draft', async () => {
    render(<AgentPinPicker node={nodeWith({ AgentId: A, AgentVersionId: V1 })} agentCatalog={client()} onPropertyChange={() => {}} />);
    await waitFor(() => expect(screen.getByTestId('agent-pin-status')).toHaveTextContent('Published'));
    expect(screen.queryByTestId('agent-newer-version')).not.toBeInTheDocument();
  });
});
