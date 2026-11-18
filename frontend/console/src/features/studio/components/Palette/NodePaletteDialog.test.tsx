// File: NodePaletteDialog.test.tsx
// Added 2026-11-14 (build-connector-operations-catalog). The Node types reference opens from Workflow Studio's palette:
// the info button on a palette node opens the reference at that type (read through the narrow node type client),
// "Node types reference" opens the whole list, "Back to palette" returns, adding a node still works, and only
// one dialog is ever open.

import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { fakeNodeTypeClient, renderHub } from '@/shared/test/agentHubFixtures';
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
    expect(screen.getByRole('dialog', { name: 'Agent details' })).toContainElement(detail);
    expect(screen.getByRole('table', { name: 'Node types' })).toBeInTheDocument();
    expect(nodeTypeClient.listNodeTypes).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('link', { name: 'Read the developer guide' })).toHaveAttribute('href', '/help/extending-node-types-and-connectors');
  });

  it('opens the whole reference from the header link and returns to the palette', async () => {
    mount();
    fireEvent.click(screen.getByTestId('palette-open-reference'));
    expect(await screen.findByRole('table', { name: 'Node types' })).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: /details$/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Back to palette' }));
    expect(screen.getByTestId('palette-add-toolkit.http')).toBeInTheDocument();
  });

  it('still adds a node from the palette', () => {
    const { onAddNode } = mount();
    fireEvent.click(screen.getByTestId('palette-add-decision'));
    expect(onAddNode).toHaveBeenCalledWith('decision');
  });

  it('shows what a node type does not edit in Studio', async () => {
    mount();
    fireEvent.click(screen.getByTestId('palette-info-harness.turn'));
    const detail = await screen.findByRole('article', { name: /node type/ });
    expect(within(detail).getAllByText(/Studio does not edit this yet/).length).toBeGreaterThan(0);
  });

  it('filters the reference by category chip and search, and keeps the filters out of the URL', async () => {
    mount();
    fireEvent.click(screen.getByTestId('palette-open-reference'));
    const group = await screen.findByRole('group', { name: 'Filter node types by category' });
    fireEvent.click(within(group).getByRole('button', { name: /^Control/ }));
    expect(screen.getByTestId('node-type-terminal')).toBeInTheDocument();
    expect(screen.queryByTestId('node-type-toolkit.http')).not.toBeInTheDocument();
    fireEvent.click(within(group).getByRole('button', { name: /^All/ }));
    fireEvent.change(screen.getByLabelText('Search node types'), { target: { value: 'timer' } });
    expect(await screen.findByTestId('node-type-wait.timer')).toBeInTheDocument();
    expect(screen.queryByTestId('node-type-harness.turn')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Search node types'), { target: { value: 'zzzz' } });
    expect(screen.getByText('No node types match')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(await screen.findByTestId('node-type-toolkit.http')).toBeInTheDocument();
  });

  it('opens a type from its Details button, and Escape closes only the drawer', async () => {
    mount();
    fireEvent.click(screen.getByTestId('palette-open-reference'));
    const button = await screen.findByRole('button', { name: 'Details for Decision' });
    button.focus();
    fireEvent.click(button);
    expect(await screen.findByRole('dialog', { name: 'Decision details' })).toBeInTheDocument();
    fireEvent.keyDown(document.body, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Decision details' })).not.toBeInTheDocument());
    expect(screen.getByRole('dialog', { name: 'Node types' })).toBeInTheDocument();
    expect(button).toHaveFocus();
  });

  it('shows the 403 state of the reference', async () => {
    mount(fakeNodeTypeClient({ listNodeTypes: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    fireEvent.click(screen.getByTestId('palette-info-toolkit.http'));
    expect(await screen.findByText(/do not have permission to view node types/)).toBeInTheDocument();
  });
});
