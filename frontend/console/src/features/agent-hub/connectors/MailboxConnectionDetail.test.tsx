/**
 * File: MailboxConnectionDetail.test.tsx
 * Added 2026-11-20 (build-email-intake). Tests of a mailbox connection's detail page: the tab strip has Email intake and no Readable
 * items or Tools tab; the Details tab shows the IMAP details of the Draft revision, editable, and saves them through the mailbox
 * details API; an Active revision's details are frozen and read-only with the reason; the Test tab runs the mailbox test job; and the
 * Email intake tab opens (asking for a project when none is in the URL).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, fakeConnectionsClient, renderFramework, revision } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { MAILBOX_CARD, MAILBOX_DETAILS, fakeIntakeClient } from '@/shared/test/intakeFixtures';
import { ConnectionDetail } from './ConnectionDetail';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const MAIL_CONNECTION = { ...CONNECTION, typeKey: 'mailbox', definitionOwned: true, name: 'AP inbox' };

/** Mounts a mailbox connection with a Draft (default) or only an Active revision. */
function mount(opts: { draft?: boolean; codes?: readonly string[]; url?: string } = {}) {
  const revisions = opts.draft === false ? [revision({ credentialTargetType: 'Mailbox' })] : CONNECTION_DETAIL.revisions;
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: MAIL_CONNECTION, revisions }) });
  const intake = fakeIntakeClient();
  renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} pollMs={5} />, {
    codes: opts.codes ?? MANAGE,
    url: opts.url ?? '/agent-hub',
    clients: { connectionsClient: connections, connectionWizardClient: fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([MAILBOX_CARD]) }), intakeClient: intake },
  });
  return { intake };
}

describe('Mailbox connection detail', () => {
  it('has an Email intake tab and no Readable items or Tools tab', async () => {
    mount();
    await screen.findByTestId('mailbox-details');
    const tabs = screen.getAllByRole('tab').map((t) => t.textContent);
    expect(tabs.map((t) => (t ?? '').replace(/ [(][0-9]+[)]$/, ''))).toEqual(['Settings', 'Email intake', 'Projects', 'Approval', 'Test', 'History', 'Advanced']);
  });

  it('shows the Draft revision details, editable, and saves them through the mailbox details API', async () => {
    const { intake } = mount();
    const section = await screen.findByTestId('mailbox-details');
    expect(intake.getMailboxDetails).toHaveBeenCalledWith(CONN_ID, CONNECTION_DETAIL.revisions[0].revisionId);
    expect(within(section).getByLabelText('IMAP server')).toHaveValue(MAILBOX_DETAILS.server);
    expect(within(section).getByLabelText('IMAP server')).toBeEnabled();
    expect(within(section).queryByLabelText('Mailbox login')).toBeNull();
    expect(screen.queryByLabelText('Base URL')).toBeNull();
    const save = within(section).getByRole('button', { name: 'Save details' });
    expect(save).toBeDisabled();
    fireEvent.change(within(section).getByLabelText('Security'), { target: { value: 'startTls' } });
    fireEvent.change(within(section).getByLabelText('Port'), { target: { value: '143' } });
    fireEvent.click(save);
    await waitFor(() => expect(intake.putMailboxDetails).toHaveBeenCalledWith(CONN_ID, { protocol: 'imap', server: 'imap.example.com', port: 143, security: 'startTls', mailboxAddress: null }));
    expect(await within(section).findByText(/Details saved/)).toBeInTheDocument();
  });

  it('freezes the details of an Active revision and says why', async () => {
    mount({ draft: false });
    const section = await screen.findByTestId('mailbox-details');
    expect(within(section).getByLabelText('IMAP server')).toBeDisabled();
    expect(within(section).getByText(/frozen together with the revision/)).toBeInTheDocument();
    expect(within(section).queryByRole('button', { name: 'Save details' })).toBeNull();
  });

  it('is read-only without permission to manage connectors', async () => {
    mount({ codes: [PERMISSIONS.agentsView] });
    const section = await screen.findByTestId('mailbox-details');
    expect(within(section).getByLabelText('IMAP server')).toBeDisabled();
    expect(within(section).getByText(/needs permission to manage connectors/)).toBeInTheDocument();
  });

  it('runs the mailbox test on the Test tab', async () => {
    const { intake } = mount({ url: '/agent-hub?ctab=test' });
    fireEvent.click(await screen.findByRole('button', { name: 'Run test' }));
    expect(await screen.findByTestId('mailbox-outcome')).toHaveTextContent('Connection OK');
    expect(intake.requestMailboxJob).toHaveBeenCalledWith(CONN_ID, 'test');
  });

  it('opens the Email intake tab and asks for a project', async () => {
    mount({ url: '/agent-hub?ctab=intake' });
    expect(await screen.findByTestId('email-intake-tab')).toBeInTheDocument();
    expect(screen.getByText(/Choose the project whose intakes you want to see/)).toBeInTheDocument();
  });
});
