// File: DeleteWorkflowDialog.test.tsx
// Proves nothing is deleted until the explicit confirm, and that a real failure is shown rather
// than closing as if the workflow were gone.

import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ApiError } from '../../../api/errors';
import { DeleteWorkflowDialog } from './DeleteWorkflowDialog';

const workflow = { workflowId: 'wf-1', name: 'Invoice approval' };

describe('DeleteWorkflowDialog', () => {
  it('names the workflow and deletes nothing when cancelled', async () => {
    const client = { deleteWorkflow: vi.fn() };
    const onClose = vi.fn();
    render(<DeleteWorkflowDialog workflow={workflow} client={client} onClose={onClose} onDeleted={vi.fn()} />);

    expect(screen.getByText('Invoice approval')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    expect(onClose).toHaveBeenCalled();
    expect(client.deleteWorkflow).not.toHaveBeenCalled();
  });

  it('styles the confirm as the danger button', () => {
    const client = { deleteWorkflow: vi.fn().mockResolvedValue(undefined) };
    render(<DeleteWorkflowDialog workflow={workflow} client={client} onClose={vi.fn()} onDeleted={vi.fn()} />);

    expect(screen.getByTestId('confirm-delete-workflow')).toHaveClass('btn-danger');
  });

  it('deletes on confirm and reports the deleted id', async () => {
    const client = { deleteWorkflow: vi.fn().mockResolvedValue(undefined) };
    const onDeleted = vi.fn();
    render(<DeleteWorkflowDialog workflow={workflow} client={client} onClose={vi.fn()} onDeleted={onDeleted} />);

    await userEvent.click(screen.getByTestId('confirm-delete-workflow'));

    expect(client.deleteWorkflow).toHaveBeenCalledWith('wf-1');
    expect(onDeleted).toHaveBeenCalledWith('wf-1');
  });

  it('treats an already-deleted workflow as done', async () => {
    const client = { deleteWorkflow: vi.fn().mockRejectedValue(new ApiError('Not found', 404, 'not-found')) };
    const onDeleted = vi.fn();
    render(<DeleteWorkflowDialog workflow={workflow} client={client} onClose={vi.fn()} onDeleted={onDeleted} />);

    await userEvent.click(screen.getByTestId('confirm-delete-workflow'));

    expect(onDeleted).toHaveBeenCalledWith('wf-1');
  });

  it('shows a real failure and keeps the dialog usable', async () => {
    const client = { deleteWorkflow: vi.fn().mockRejectedValue(new ApiError('Server exploded', 500, 'unknown')) };
    const onDeleted = vi.fn();
    render(<DeleteWorkflowDialog workflow={workflow} client={client} onClose={vi.fn()} onDeleted={onDeleted} />);

    await userEvent.click(screen.getByTestId('confirm-delete-workflow'));

    expect(await screen.findByRole('alert')).toHaveTextContent('Server exploded');
    expect(onDeleted).not.toHaveBeenCalled();
    expect(screen.getByTestId('confirm-delete-workflow')).toBeEnabled();
  });
});
