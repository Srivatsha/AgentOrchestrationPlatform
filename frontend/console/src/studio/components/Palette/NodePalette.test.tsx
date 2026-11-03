// File: NodePalette.test.tsx
// The palette and the "add next step" popover must both be searchable and grouped, and must keep
// firing onAdd/onSelect with the type id.

import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { AddNextNodeMenu } from '../Canvas/AddNextNodeMenu';
import { NodePalette } from './NodePalette';

const registry = buildNodeTypeRegistry(['HttpApi']);

describe('NodePalette', () => {
  it('groups every node type under section headings', () => {
    render(<NodePalette nodeTypes={registry} onAddNode={() => {}} catalogStatus="ready" />);

    for (const title of ['Actions', 'Logic', 'Human', 'Flow control']) {
      expect(screen.getByTestId(`palette-group-${title}`)).toBeInTheDocument();
    }
    const flow = screen.getByTestId('palette-group-Flow control');
    expect(within(flow).getByTestId('palette-add-parallel.fork')).toBeInTheDocument();
    expect(within(flow).getByTestId('palette-add-wait.timer')).toBeInTheDocument();
    expect(within(screen.getByTestId('palette-group-Actions')).getByTestId('palette-add-toolkit.http')).toBeInTheDocument();
  });

  it('filters as you type and hides sections with no match', async () => {
    render(<NodePalette nodeTypes={registry} onAddNode={() => {}} catalogStatus="ready" />);

    await userEvent.type(screen.getByTestId('palette-search'), 'join');

    expect(screen.getByTestId('palette-add-parallel.join')).toBeInTheDocument();
    expect(screen.queryByTestId('palette-add-toolkit.http')).not.toBeInTheDocument();
    expect(screen.queryByTestId('palette-group-Actions')).not.toBeInTheDocument();
  });

  it('says so when nothing matches', async () => {
    render(<NodePalette nodeTypes={registry} onAddNode={() => {}} catalogStatus="ready" />);

    await userEvent.type(screen.getByTestId('palette-search'), 'qqqq');

    expect(screen.getByTestId('palette-no-results')).toHaveTextContent('qqqq');
  });

  it('still adds the clicked type', async () => {
    const onAdd = vi.fn();
    render(<NodePalette nodeTypes={registry} onAddNode={onAdd} catalogStatus="ready" />);

    await userEvent.click(screen.getByTestId('palette-add-loop.foreach'));

    expect(onAdd).toHaveBeenCalledWith('loop.foreach');
  });
});

describe('AddNextNodeMenu', () => {
  function renderMenu(onSelectType = vi.fn()) {
    render(
      <svg>
        <AddNextNodeMenu anchorPosition={{ x: 0, y: 0 }} nodeTypes={registry} onSelectType={onSelectType} onClose={() => {}} />
      </svg>,
    );
    return onSelectType;
  }

  it('shows grouped types and filters by the search box', async () => {
    renderMenu();

    expect(screen.getByRole('group', { name: 'Flow control' })).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Search node types'), 'fork');

    expect(screen.getByRole('button', { name: 'Parallel Fork' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Toolkit Action' })).not.toBeInTheDocument();
  });

  it('selects by type id', () => {
    const onSelect = renderMenu();

    fireEvent.click(screen.getByRole('button', { name: 'Call Workflow' }));

    expect(onSelect).toHaveBeenCalledWith('workflow.call');
  });
});
