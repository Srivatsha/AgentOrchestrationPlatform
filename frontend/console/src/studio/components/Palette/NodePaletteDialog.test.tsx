// File: NodePaletteDialog.test.tsx
// Added 2026-11-14 (build-connector-operations-catalog). The Node types reference opens from Workflow Studio's palette:
// the info button on a palette node opens the reference at that type (read through the narrow node type client),
// "Node types reference" opens the whole list, "Back to palette" returns, adding a node still works, and only
// one dialog is ever open.

import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../api/errors';
import { PERMISSIONS } from '../../../auth/permissions';
import { fakeNodeTypeClient, renderHub } from '../../../test/agentHubFixtures';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { NodePaletteDialog } from './NodePaletteDialog';

const registry = buildNodeTypeRegistry(['HttpApi']);

/** Mounts the palette dialog with a faked node type client. */
function mount(nodeTypeClient = fakeNodeTypeClient(), onAddNode = vi.fn()) {
  renderHub(<NodePaletteDialog nodeTypes={registry} onAddNode={onAddNode} catalogStatus="ready" onClose={() => {}} />, { codes: [PERMISSIONS.workflowsView], clients: { nodeTypeReferenceClient: nodeTypeClient } });
  return { nodeTypeClient, onAddNode };
}

describe('NodePaletteDialog: the Node types reference from the palette', () => {
  it('gives every palette node an info button', () => {
    mount();
    for (const typeId of registry.keys()) {
      expect(screen.getByTestId(`palette-info-${typeId}`)).toHaveAccessibleName(/About the .* node type/);
    }
  });

  it('opens the reference at the type whose info button was chosen', async () => {
    const { nodeTypeClient } = mount();
    fireEvent.click(screen.getByTestId('palette-info-agent.invoke'));
    const detail = await screen.findByRole('article', { name: 'Agent node type' });
    expect(within(detail).getByRole('region', { name: 'Properties' })).toBeInTheDocument();
    expect(within(detail).getByRole('region', { name: 'Outputs' })).toBeInTheDocument();
    expect(within(detail).getByRole('region', { name: 'Retry and failure' })).toBeInTheDocument();
    expect(within(detail).getByRole('region', { name: 'Limits' })).toBeInTheDocument();
    expect(within(detail).getByRole('region', { name: 'Example' })).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Node type list' }).querySelector('[aria-current="true"]')).toHaveTextContent('agent.invoke');
    expect(screen.getAllByRole('dialog')).toHaveLength(1);
    expect(nodeTypeClient.listNodeTypes).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('link', { name: 'Read the developer guide' })).toHaveAttribute('href', '/help/extending-node-types-and-connectors');
  });

  it('opens the whole reference from the header link and returns to the palette', async () => {
    mount();
    fireEvent.click(screen.getByTestId('palette-open-reference'));
    expect(await screen.findByRole('navigation', { name: 'Node type list' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Back to palette' }));
    expect(screen.getByTestId('palette-add-toolkit.http')).toBeInTheDocument();
  });

  it('still adds a node from the palette', () => {
    const { onAddNode } = mount();
    fireEvent.click(screen.getByTestId('palette-add-decision'));
    expect(onAddNode).toHaveBeenCalledWith('decision');
  });

  it('searches the reference and shows what a node type does not edit in Studio', async () => {
    mount();
    fireEvent.click(screen.getByTestId('palette-info-harness.turn'));
    const detail = await screen.findByRole('article', { name: /node type/ });
    expect(within(detail).getAllByText(/Studio does not edit this yet/).length).toBeGreaterThan(0);
    fireEvent.change(screen.getByLabelText('Search node types'), { target: { value: 'timer' } });
    await waitFor(() => expect(screen.queryByText('harness.turn')).not.toBeInTheDocument(), { timeout: 5000 });
    expect(within(screen.getByRole('navigation', { name: 'Node type list' })).getByText('wait.timer')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Search node types'), { target: { value: 'zzzz' } });
    expect(screen.getByText('No node types match')).toBeInTheDocument();
  });

  it('shows the 403 state of the reference', async () => {
    mount(fakeNodeTypeClient({ listNodeTypes: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    fireEvent.click(screen.getByTestId('palette-info-toolkit.http'));
    expect(await screen.findByText(/do not have permission to view node types/)).toBeInTheDocument();
  });
});
