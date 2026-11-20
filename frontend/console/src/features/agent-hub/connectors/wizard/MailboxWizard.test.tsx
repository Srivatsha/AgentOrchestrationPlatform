/**
 * File: MailboxWizard.test.tsx
 * Added 2026-11-20 (build-email-intake). Component tests of the Mailbox plug-in of the connection wizard, with the wizard and intake
 * clients faked: the Mailbox card draws the schema form (server, port, security, mailbox login) with no secret field and no
 * protocol choice, Microsoft 365 is said to be unavailable, the card is "coming soon" and cannot be chosen when the server says so,
 * the save body carries the `mailbox` block with scope target type Mailbox, Test words every outcome (OK with the server's
 * capabilities, a refused login with the allowed-hosts link, an auth failure, the rate limit), Discover lists folder names as plain
 * text, and Review has no "Will read" row and points at the Email intake tab.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeScopesClient, fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { MAILBOX_CARD, fakeIntakeClient, folderJob, mailboxJob } from '@/shared/test/intakeFixtures';
import { mailboxAdapter } from './mailboxAdapter';
import { ConnectionWizard } from './ConnectionWizard';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Mounts the wizard with the Mailbox card available (or coming soon). */
function mount(intake = fakeIntakeClient(), codes: readonly string[] = MANAGE, card = MAILBOX_CARD) {
  const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([card]) });
  renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={vi.fn()} pollMs={5} />, { codes, clients: { connectionWizardClient: wizard, credentialScopesClient: fakeScopesClient(), intakeClient: intake } });
  return { wizard, intake };
}

/** Chooses Mailbox and fills the minimum of Details. */
async function toDetails() {
  fireEvent.click(await screen.findByTestId('type-card-mailbox'));
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'AP inbox' } });
  fireEvent.change(screen.getByLabelText('IMAP server'), { target: { value: 'imap.example.com' } });
}

/** Saves Details and lands on Test. */
async function toTest() {
  await toDetails();
  fireEvent.change(screen.getByLabelText('Mailbox login'), { target: { value: 'orders-read' } });
  fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
  await screen.findByTestId('mailbox-test');
}

describe('Mailbox Details', () => {
  it('draws the schema form with no secret field and no protocol choice, and says Microsoft 365 is not available yet', async () => {
    mount();
    await toDetails();
    for (const label of ['Name', 'Description', 'IMAP server', 'Port', 'Security', 'Mailbox login']) expect(screen.getByLabelText(label)).toBeInTheDocument();
    expect(screen.getByLabelText('Port')).toHaveValue(993);
    expect(screen.getByLabelText('Security')).toHaveValue('implicitTls');
    expect(screen.queryByLabelText('Protocol')).toBeNull();
    expect(screen.queryByLabelText('Mailbox address')).toBeNull();
    expect(document.querySelector('input[type="password"]')).toBeNull();
    expect(screen.getByText(/Microsoft 365 is not available yet/)).toBeInTheDocument();
    const options = Array.from(screen.getByLabelText('Security').querySelectorAll('option')).map((o) => o.value);
    expect(options).toEqual(['implicitTls', 'startTls']);
  });

  it('cannot choose a card that is coming soon', async () => {
    mount(fakeIntakeClient(), MANAGE, { ...MAILBOX_CARD, status: 'comingSoon', formSchema: null, test: null, discover: [] });
    const card = await screen.findByTestId('type-card-mailbox');
    expect(card).toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(card);
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled();
  });

  it('checks the server and the login before saving, then saves the mailbox block with target type Mailbox', async () => {
    const { wizard } = mount();
    await toDetails();
    fireEvent.change(screen.getByLabelText('IMAP server'), { target: { value: 'imap.example.com/inbox' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    expect(await screen.findByText(/Use a host name or IP address only/)).toBeInTheDocument();
    expect(await screen.findByText('Mailbox login is required.')).toBeInTheDocument();
    expect(wizard.create).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('IMAP server'), { target: { value: 'imap.example.com' } });
    fireEvent.change(screen.getByLabelText('Security'), { target: { value: 'startTls' } });
    fireEvent.change(screen.getByLabelText('Port'), { target: { value: '143' } });
    fireEvent.change(screen.getByLabelText('Mailbox login'), { target: { value: 'orders-read' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await waitFor(() => expect(wizard.create).toHaveBeenCalled());
    const body = wizard.create.mock.calls[0][0];
    expect(body).toMatchObject({ typeKey: 'mailbox', name: 'AP inbox', credentialTargetType: 'Mailbox', credentialScopeName: 'orders-read', mailbox: { protocol: 'imap', server: 'imap.example.com', port: 143, security: 'startTls', mailboxAddress: null } });
    expect(body).not.toHaveProperty('baseUrl');
    expect(body).not.toHaveProperty('operations');
    expect(JSON.stringify(body)).not.toMatch(/password|secret/i);
  });
});

describe('Mailbox Test', () => {
  it('says the server is reachable and what it supports', async () => {
    const { intake } = mount(fakeIntakeClient({ requestMailboxJob: vi.fn().mockResolvedValue(mailboxJob({ keywordsSupported: true, moveSupported: false })) }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    const outcome = await screen.findByTestId('mailbox-outcome');
    expect(outcome).toHaveTextContent('Connection OK');
    expect(outcome).toHaveTextContent('No message was read');
    expect(screen.getByTestId('mailbox-capabilities')).toHaveTextContent('accepts custom keywords');
    expect(screen.getByTestId('mailbox-capabilities')).toHaveTextContent('cannot move messages');
    expect(intake.requestMailboxJob).toHaveBeenCalledWith(expect.any(String), 'test');
  });

  it('polls a pending job until it finishes', async () => {
    mount(fakeIntakeClient({ requestMailboxJob: vi.fn().mockResolvedValue(mailboxJob({ status: 'Pending', resultCode: null, keywordsSupported: null, moveSupported: null })) }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByTestId('mailbox-progress')).toHaveTextContent('Waiting for a Runner');
    expect(await screen.findByTestId('mailbox-outcome')).toHaveAttribute('data-tone', 'success');
  });

  it('words a refused login and, for an Admin, links to Allowed hosts', async () => {
    mount(fakeIntakeClient({ requestMailboxJob: vi.fn().mockResolvedValue(mailboxJob({ resultCode: 'HOST_NOT_LISTED', keywordsSupported: null, moveSupported: null })) }), [...MANAGE, PERMISSIONS.credentialsHostsManage]);
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/not on the allowed hosts for login orders-read/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Allowed hosts (new tab)' })).toBeInTheDocument();
  });

  it('tells a person who is not an Admin to ask one', async () => {
    mount(fakeIntakeClient({ requestMailboxJob: vi.fn().mockResolvedValue(mailboxJob({ resultCode: 'HOST_NOT_LISTED' })) }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/Ask an Admin to open Agent Hub/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Allowed hosts/ })).toBeNull();
  });

  it('words an auth failure and the rate limit', async () => {
    const { intake } = mount(fakeIntakeClient({ requestMailboxJob: vi.fn().mockResolvedValue(mailboxJob({ resultCode: 'AUTH_FAILED', keywordsSupported: null, moveSupported: null })) }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/The server refused the login/)).toBeInTheDocument();
    intake.requestMailboxJob.mockRejectedValueOnce(new ApiError('Too many', 429, 'unknown', 'TEST_RATE_LIMITED'));
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/Too many tests or folder lists just now/)).toBeInTheDocument();
  });
});

describe('Mailbox Discover and Review', () => {
  it('lists folder names as plain text, never as markup', async () => {
    mount(fakeIntakeClient({ requestMailboxJob: vi.fn().mockResolvedValue(folderJob()) }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.click(await screen.findByRole('button', { name: 'List folders' }));
    const list = await screen.findByTestId('folders-list');
    expect(list).toHaveTextContent('INBOX');
    expect(list).toHaveTextContent('Invoices/2026');
    expect(list.textContent).toContain('<b>Archive</b>');
    expect(list.querySelector('b')).toBeNull();
    expect(screen.getByTestId('folders-outcome')).toHaveTextContent('Folders found');
  });

  it('shows the review without a Will read row and points at the Email intake tab', async () => {
    mount();
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('folders-panel');
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const review = await screen.findByTestId('review-step');
    expect(review).toHaveTextContent('IMAP over TLS');
    expect(review).toHaveTextContent('imap.example.com:993');
    expect(review).toHaveTextContent('orders-read (mailbox login). The secret stays in the vault.');
    expect(review).not.toHaveTextContent('Will read');
    expect(review).toHaveTextContent('Intakes come after approval');
    expect(review).not.toHaveTextContent('Tools come after approval');
  });
});

describe('mailboxAdapter', () => {
  it('maps details to and from form values, defaulting to port 993 and implicit TLS', () => {
    expect(mailboxAdapter.toDetails({ server: ' imap.example.com ', port: '', security: '' })).toEqual({ protocol: 'imap', server: 'imap.example.com', port: 993, security: 'implicitTls', mailboxAddress: null });
    expect(mailboxAdapter.fromDetails({ protocol: 'imap', server: 's', port: 143, security: 'startTls', mailboxAddress: null })).toMatchObject({ server: 's', port: '143', security: 'startTls' });
  });

  it('refuses a plain security value and a port out of range', () => {
    expect(mailboxAdapter.validate({ server: 's.example.com', port: '70000', security: 'none' })).toMatchObject({ port: expect.any(String), security: expect.any(String) });
    expect(mailboxAdapter.validate({ server: '', port: '993', security: 'implicitTls' }).server).toBeDefined();
  });
});
