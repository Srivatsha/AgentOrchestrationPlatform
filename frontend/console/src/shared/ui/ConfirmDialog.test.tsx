/**
 * File: ConfirmDialog.test.tsx
 * Proves the ConfirmDialog tone: the default confirm is the primary button, `tone="danger"` makes it
 * the solid danger button, Cancel stays the focused safe default, and the callbacks fire.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ConfirmDialog } from './ConfirmDialog';

describe('ConfirmDialog tone', () => {
  it('uses the primary button by default', () => {
    render(<ConfirmDialog title="Publish" confirmLabel="Publish" onConfirm={() => {}} onCancel={() => {}}>Body</ConfirmDialog>);
    expect(screen.getByRole('button', { name: 'Publish' })).toHaveClass('btn-primary');
    expect(screen.getByRole('button', { name: 'Publish' })).not.toHaveClass('btn-danger');
  });

  it('uses the solid danger button for tone="danger", with Cancel focused first', async () => {
    const user = userEvent.setup();
    const onConfirm = vi.fn();
    const onCancel = vi.fn();
    render(<ConfirmDialog title="Delete asset" confirmLabel="Delete" tone="danger" onConfirm={onConfirm} onCancel={onCancel}>Body</ConfirmDialog>);
    const confirm = screen.getByRole('button', { name: 'Delete' });
    expect(confirm).toHaveClass('btn-danger');
    expect(confirm).not.toHaveClass('btn-primary');
    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
    await user.click(confirm);
    expect(onConfirm).toHaveBeenCalledOnce();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onCancel).toHaveBeenCalledOnce();
  });
});
