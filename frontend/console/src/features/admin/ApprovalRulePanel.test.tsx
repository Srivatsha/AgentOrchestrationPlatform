/**
 * File: ApprovalRulePanel.test.tsx
 * Added 2026-12-02 (build-simple-approvals). Proves the "Require a second person" switch: it shows the rule; a tenant Admin turns it OFF only after a
 * confirmation (Cancel changes nothing, the confirm button sends `put(false)`); turning it ON is immediate with no confirmation; a caller who cannot
 * change it sees a disabled switch and a read-only note; and a server refusal keeps the old state with a plain sentence.
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { fakeApprovalSettingsClient } from '@/shared/test/fakeApprovalSettingsClient';
import { ApprovalRulePanel } from './ApprovalRulePanel';

/** Mounts the panel over a fake settings client. */
function mount(initial: Parameters<typeof fakeApprovalSettingsClient>[0] = { canChange: true }) {
  const client = fakeApprovalSettingsClient(initial);
  render(
    <ClientProvider clients={{ approvalSettingsClient: client }}>
      <ApprovalRulePanel />
    </ClientProvider>,
  );
  return client;
}

describe('ApprovalRulePanel', () => {
  it('shows the rule on by default with a plain explanation', async () => {
    mount();
    const box = await screen.findByRole('checkbox', { name: 'Require a second person to approve' });
    expect(box).toBeChecked();
    expect(box).toBeEnabled();
    expect(screen.getByTestId('approval-rule-state')).toHaveTextContent('a second person is required');
  });

  it('asks before turning it off, and Cancel changes nothing', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Require a second person to approve' }));
    const dialog = await screen.findByRole('dialog');
    expect(client.put).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(client.put).not.toHaveBeenCalled();
    expect(screen.getByRole('checkbox', { name: 'Require a second person to approve' })).toBeChecked();
  });

  it('turns it off after the confirmation', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Require a second person to approve' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Turn off' }));
    await waitFor(() => expect(client.put).toHaveBeenCalledWith(false));
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'Require a second person to approve' })).not.toBeChecked());
    expect(screen.getByTestId('approval-rule-state')).toHaveTextContent('Makers can approve their own items');
  });

  it('turns it on at once with no confirmation', async () => {
    const client = mount({ canChange: true, requireSecondPerson: false });
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Require a second person to approve' }));
    await waitFor(() => expect(client.put).toHaveBeenCalledWith(true));
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('is read only for a caller who cannot change it', async () => {
    mount({ canChange: false });
    expect(await screen.findByRole('checkbox', { name: 'Require a second person to approve' })).toBeDisabled();
    expect(screen.getByText(/only a tenant Admin can change it/)).toBeInTheDocument();
  });

  it('keeps the old state and says why when the server refuses', async () => {
    const client = mount();
    client.put.mockRejectedValueOnce(new ApiError('Forbidden', 403, 'forbidden'));
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Require a second person to approve' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Turn off' }));
    expect(await screen.findByText('Only a tenant Admin can change this rule.')).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Require a second person to approve' })).toBeChecked();
  });
});
