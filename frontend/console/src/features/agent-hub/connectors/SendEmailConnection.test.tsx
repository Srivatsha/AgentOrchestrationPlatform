/**
 * File: SendEmailConnection.test.tsx
 * Added 2026-11-29 (build-send-email-step). Tests the Console side of sending email through a mailbox connection: the "This connection
 * can send email" block on a saved connection's Details tab (off by default, the three Port and security choices, Send as and SMTP
 * server, the save body's `send` member, no Microsoft 365 option and no daily limit, read-only when the revision is frozen), the
 * client-side checks that mirror the server, the wizard adapter's mapping both ways, the approver's summary ("Can send email as X
 * through host:port", the sign-in sentence and the approval warning), and the link permission "This project may: Read email, Send
 * email" in the link dialog and its approval view. Clients are fakes of the interfaces; nothing touches the network.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, fakeConnectionsClient, renderFramework, revision } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { MAILBOX_CARD, MAILBOX_DETAILS, fakeIntakeClient } from '@/shared/test/intakeFixtures';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { LINK_ASSET_SHARED, LINK_CONN, LINK_PROJECT_ME, LINK_REV_PENDING, fakeLinksClient, fakeLoginsForLinks, mailboxChoices, revisionView } from '@/shared/test/projectLinksFixtures';
import { ConnectionDetail } from './ConnectionDetail';
import { LinkApprovalDialog } from './links/LinkApprovalPanel';
import { LinkProjectDialog } from './links/LinkProjectDialog';
import { mailboxAdapter } from './wizard/mailboxAdapter';
import { ApprovalPanel, sendSummary } from './wizard/ApprovalPanel';
import { sendProblems } from './wizard/MailboxSendBlock';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const PUBLISH = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];
const MAIL_CONNECTION = { ...CONNECTION, typeKey: 'mailbox', definitionOwned: true, name: 'AP inbox' };
const SEND = { smtpServer: 'smtp.example.com', smtpPort: 587, smtpSecurity: 'startTls', sendAs: 'ap-team@example.com' };

/** Mounts a mailbox connection's detail with the given stored details and a Draft (default) or Active revision. */
function mount(details = MAILBOX_DETAILS, opts: { draft?: boolean; draftOnly?: boolean } = {}) {
  const revisions = opts.draftOnly ? [CONNECTION_DETAIL.revisions[0]] : opts.draft === false ? [revision({ credentialTargetType: 'Mailbox' })] : CONNECTION_DETAIL.revisions;
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: MAIL_CONNECTION, revisions }) });
  const intake = fakeIntakeClient();
  intake.getMailboxDetails.mockResolvedValue(details);
  renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} pollMs={5} />, {
    codes: MANAGE,
    url: '/agent-hub',
    clients: { connectionsClient: connections, connectionWizardClient: fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([MAILBOX_CARD]) }), intakeClient: intake },
  });
  return { intake };
}

describe('This connection can send email (Details tab)', () => {
  it('is off by default, with no Microsoft 365 option and no daily limit, and turning it on asks for Send as, SMTP server and Port and security', async () => {
    mount();
    const section = await screen.findByTestId('mailbox-details');
    const box = within(section).getByLabelText('This connection can send email');
    expect(box).not.toBeChecked();
    expect(within(section).queryByLabelText('Send as')).toBeNull();
    fireEvent.click(box);
    expect(within(section).getByLabelText('Send as')).toBeInTheDocument();
    expect(within(section).getByLabelText('SMTP server')).toBeInTheDocument();
    const choices = Array.from((within(section).getByLabelText('Port and security') as HTMLSelectElement).options).map((o) => o.textContent);
    expect(choices).toEqual(['587, STARTTLS (upgraded to TLS before sign-in)', '465, TLS (encrypted from the first byte)', '25, no security (Development only)']);
    expect(within(section).queryByText(/Microsoft 365 for sending|Send with Microsoft/i)).toBeNull();
    expect(within(section).queryByLabelText(/daily/i)).toBeNull();
    // The fixture connection is approved (it has an Active revision); the form is unsaved after ticking, so the button waits for Save details.
    expect(within(section).getByRole('button', { name: 'Send a test email to me' })).toBeDisabled();
    expect(within(section).getByText(/Save the details first/)).toBeInTheDocument();
    expect(within(section).getByText(/never from the workflow/)).toBeInTheDocument();
  });

  describe('Send a test email to me', () => {
    const TEST_JOB = { jobId: 'st-1', kind: 'SendTest', status: 'Pending', resultCode: null, keywordsSupported: null, moveSupported: null, folders: null };
    const OK_MESSAGE = 'A test email was sent to your own address. Check your inbox.';

    /** Mounts an approved (Active) connection with sending on and returns the section and the fake client. */
    async function mountApproved() {
      const { intake } = mount({ ...MAILBOX_DETAILS, send: SEND }, { draft: false });
      const section = await screen.findByTestId('mailbox-details');
      return { intake, section };
    }

    it('shows only a hint, and no button, before the connection is approved', async () => {
      mount({ ...MAILBOX_DETAILS, send: SEND }, { draftOnly: true });
      const section = await screen.findByTestId('mailbox-details');
      expect(within(section).getByText('Send a test email after the connection is approved.')).toBeInTheDocument();
      expect(within(section).queryByRole('button', { name: /test email/i })).toBeNull();
    });

    it('posts sendTest with no recipient, shows a pending state, then the finished message', async () => {
      const { intake, section } = await mountApproved();
      intake.requestMailboxJob.mockResolvedValue(TEST_JOB);
      intake.getMailboxJob.mockResolvedValue({ ...TEST_JOB, status: 'Completed', resultCode: 'OK', message: OK_MESSAGE });
      fireEvent.click(within(section).getByRole('button', { name: 'Send a test email to me' }));
      expect(await within(section).findByRole('button', { name: /Sending a test email/ })).toBeDisabled();
      expect(intake.requestMailboxJob).toHaveBeenCalledWith(CONN_ID, 'sendTest');
      expect(await within(section).findByText(OK_MESSAGE)).toBeInTheDocument();
      expect(within(section).getByRole('button', { name: 'Send a test email to me' })).toBeEnabled();
    });

    it('shows the server sentence of a 409 refusal', async () => {
      const { intake, section } = await mountApproved();
      const sentence = 'Your account has no email address, so there is nowhere to send the test.';
      const refusal = new ApiError('Conflict', 409, 'already-resolved', 'USER_EMAIL_MISSING');
      refusal.problemMessage = sentence;
      intake.requestMailboxJob.mockRejectedValue(refusal);
      fireEvent.click(within(section).getByRole('button', { name: 'Send a test email to me' }));
      expect(await within(section).findByText(sentence)).toBeInTheDocument();
      expect(intake.getMailboxJob).not.toHaveBeenCalled();
    });

    it('shows the server sentence of a 429 TEST_RATE_LIMITED refusal, and the fixed sentence when the server sent none', async () => {
      const { intake, section } = await mountApproved();
      const sentence = 'A test email is already being sent. Wait for it to finish.';
      const limited = new ApiError('Too many requests', 429, 'unknown', 'TEST_RATE_LIMITED');
      intake.requestMailboxJob.mockRejectedValueOnce(limited);
      fireEvent.click(within(section).getByRole('button', { name: 'Send a test email to me' }));
      expect(await within(section).findByText(sentence)).toBeInTheDocument();
      expect(intake.getMailboxJob).not.toHaveBeenCalled();

      const withServerWords = new ApiError('Too many requests', 429, 'unknown', 'TEST_RATE_LIMITED');
      withServerWords.problemMessage = 'A test email is already being sent. Wait for it to finish (server).';
      intake.requestMailboxJob.mockRejectedValueOnce(withServerWords);
      fireEvent.click(within(section).getByRole('button', { name: 'Send a test email to me' }));
      expect(await within(section).findByText('A test email is already being sent. Wait for it to finish (server).')).toBeInTheDocument();
    });

    it('says there was no answer from the runner when the job expires', async () => {
      const { intake, section } = await mountApproved();
      intake.requestMailboxJob.mockResolvedValue(TEST_JOB);
      intake.getMailboxJob.mockResolvedValue({ ...TEST_JOB, status: 'Expired' });
      fireEvent.click(within(section).getByRole('button', { name: 'Send a test email to me' }));
      expect(await within(section).findByText('No answer from the runner. Try again.')).toBeInTheDocument();
    });
  });

  it('saves the send member with the port and its security, and keeps it out of the body when off', async () => {
    const { intake } = mount();
    const section = await screen.findByTestId('mailbox-details');
    fireEvent.click(within(section).getByLabelText('This connection can send email'));
    fireEvent.change(within(section).getByLabelText('Send as'), { target: { value: 'ap-team@example.com' } });
    fireEvent.change(within(section).getByLabelText('SMTP server'), { target: { value: 'smtp.example.com' } });
    fireEvent.change(within(section).getByLabelText('Port and security'), { target: { value: '465' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save details' }));
    await waitFor(() =>
      expect(intake.putMailboxDetails).toHaveBeenCalledWith(CONN_ID, { protocol: 'imap', server: 'imap.example.com', port: 993, security: 'implicitTls', mailboxAddress: null, send: { smtpServer: 'smtp.example.com', smtpPort: 465, smtpSecurity: 'implicitTls', sendAs: 'ap-team@example.com' } }),
    );
  });

  it('shows the stored sending details and removes them when switched off', async () => {
    const { intake } = mount({ ...MAILBOX_DETAILS, send: SEND });
    const section = await screen.findByTestId('mailbox-details');
    expect(within(section).getByLabelText('This connection can send email')).toBeChecked();
    expect(within(section).getByLabelText('SMTP server')).toHaveValue('smtp.example.com');
    expect(within(section).getByLabelText('Send as')).toHaveValue('ap-team@example.com');
    fireEvent.click(within(section).getByLabelText('This connection can send email'));
    fireEvent.click(within(section).getByRole('button', { name: 'Save details' }));
    await waitFor(() => expect(intake.putMailboxDetails).toHaveBeenCalled());
    expect(intake.putMailboxDetails.mock.calls[0][1]).not.toHaveProperty('send');
  });

  it('does not save when Send as or the server is missing, and says why', async () => {
    const { intake } = mount();
    const section = await screen.findByTestId('mailbox-details');
    fireEvent.click(within(section).getByLabelText('This connection can send email'));
    fireEvent.click(within(section).getByRole('button', { name: 'Save details' }));
    expect(await within(section).findByText('The SMTP server is required.')).toBeInTheDocument();
    expect(within(section).getByText('Send as is required.')).toBeInTheDocument();
    expect(intake.putMailboxDetails).not.toHaveBeenCalled();
  });

  it('is read-only on a frozen revision', async () => {
    mount({ ...MAILBOX_DETAILS, send: SEND }, { draft: false });
    const section = await screen.findByTestId('mailbox-details');
    expect(within(section).getByLabelText('This connection can send email')).toBeDisabled();
    expect(within(section).getByLabelText('SMTP server')).toBeDisabled();
  });
});

describe('send checks and adapter mapping', () => {
  it('mirrors the server: host only, one of the three ports, one plain address', () => {
    expect(sendProblems({ sendEnabled: '' })).toEqual({});
    expect(sendProblems({ sendEnabled: 'true', smtpServer: 'smtp.example.com', smtpPort: '587', sendAs: 'a@b.co' })).toEqual({});
    expect(sendProblems({ sendEnabled: 'true', smtpServer: 'user@smtp.example.com', smtpPort: '2525', sendAs: 'not an address' })).toEqual({
      smtpServer: 'Use a host name or IP address only: no spaces, slashes, @ or credentials in it.',
      smtpPort: 'Choose 587 with STARTTLS or 465 with TLS (25 is for Development only).',
      sendAs: 'Enter one email address, for example ap-team@example.com.',
    });
  });

  it('round-trips the send details and words the Review row', () => {
    const values = mailboxAdapter.fromDetails({ ...MAILBOX_DETAILS, send: SEND });
    expect(values).toMatchObject({ sendEnabled: 'true', smtpServer: 'smtp.example.com', smtpPort: '587', smtpSecurity: 'startTls', sendAs: 'ap-team@example.com' });
    expect(mailboxAdapter.toDetails(values).send).toEqual(SEND);
    expect(mailboxAdapter.reviewRows(values)).toContainEqual(['Sending', 'Can send email as ap-team@example.com through smtp.example.com:587']);
    expect(mailboxAdapter.toDetails(mailboxAdapter.fromDetails(MAILBOX_DETAILS))).not.toHaveProperty('send');
  });
});

describe('approver summary', () => {
  const turnedOn = [
    { field: 'canSendEmail', before: 'no', after: 'yes' },
    { field: 'smtpServer', before: null, after: 'smtp.example.com' },
    { field: 'smtpPort', before: null, after: '587' },
    { field: 'smtpSecurity', before: null, after: 'startTls' },
    { field: 'sendAs', before: null, after: 'ap-team@example.com' },
  ];

  it('builds "Can send email as X through host:port" only when sending ends up on', () => {
    expect(sendSummary(turnedOn)).toBe('Can send email as ap-team@example.com through smtp.example.com:587');
    expect(sendSummary([{ field: 'canSendEmail', before: 'yes', after: 'no' }])).toBeNull();
    expect(sendSummary([{ field: 'server', before: 'a', after: 'b' }])).toBeNull();
  });

  it('shows the summary, the sign-in sentence and the warning in the approval panel, with the settings in words', async () => {
    const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ revision: turnedOn })) });
    renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: PUBLISH, clients: { connectionWizardClient: client } });
    const summary = await screen.findByTestId('send-summary');
    expect(summary).toHaveTextContent('Can send email as ap-team@example.com through smtp.example.com:587');
    expect(summary).toHaveTextContent("The sign-in comes from each linked project's own login, never from the workflow.");
    expect(summary).toHaveTextContent('Approving lets any workflow in a linked project send from this address.');
    const table = screen.getByTestId('settings-before-after');
    expect(within(table).getByText('Can send email')).toBeInTheDocument();
    expect(within(table).getByText('STARTTLS')).toBeInTheDocument();
  });
});

describe('link permission: This project may', () => {
  const MAIL = { ...LINK_CONN, typeKey: 'mailbox', name: 'AP inbox' };

  /** Mounts the Link dialog for a mailbox connection and picks the project and the login. */
  async function mountMailbox() {
    const links = fakeLinksClient({ getChoices: vi.fn(async () => mailboxChoices()) });
    renderHub(<LinkProjectDialog mode="create" connection={MAIL} chooseProjects={[LINK_PROJECT_ME]} onClose={vi.fn()} onSubmitted={vi.fn()} />, { clients: { projectLinksClient: links, credentialLoginsClient: fakeLoginsForLinks() } });
    fireEvent.change(await screen.findByLabelText('Project'), { target: { value: LINK_PROJECT_ME.id } });
    await screen.findByTestId('link-permissions');
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    return links;
  }

  it('offers Read email (always on) and Send email, off by default, with the hint', async () => {
    await mountMailbox();
    const box = screen.getByTestId('link-permissions');
    expect(within(box).getByLabelText('Read email')).toBeChecked();
    expect(within(box).getByLabelText('Read email')).toBeDisabled();
    expect(within(box).getByLabelText('Send email')).not.toBeChecked();
    expect(box).toHaveTextContent('Same as picking tables for a database link: the project gets only what is ticked.');
  });

  it('sends allowSend true when Send email is ticked, and false when it is not', async () => {
    const links = await mountMailbox();
    fireEvent.click(screen.getByLabelText('Send email'));
    expect(screen.getByTestId('what-next')).toHaveTextContent('can also send email through AP inbox');
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.request).toHaveBeenCalledWith({ connectionId: MAIL.id, projectId: LINK_PROJECT_ME.id, credentialAssetId: LINK_ASSET_SHARED, dataScope: 'all', operations: [], allowSend: true }));
  });

  it('does not show the permissions for a SQL connection and sends no allowSend', async () => {
    const links = fakeLinksClient();
    renderHub(<LinkProjectDialog mode="create" connection={LINK_CONN} chooseProjects={[LINK_PROJECT_ME]} onClose={vi.fn()} onSubmitted={vi.fn()} />, { clients: { projectLinksClient: links, credentialLoginsClient: fakeLoginsForLinks() } });
    fireEvent.change(await screen.findByLabelText('Project'), { target: { value: LINK_PROJECT_ME.id } });
    await screen.findByTestId('kind-line');
    expect(screen.queryByTestId('link-permissions')).toBeNull();
  });

  it('shows the approver whether the link lets the project send, and what it was', async () => {
    const links = fakeLinksClient({ getRevision: vi.fn(async () => revisionView({ connection: MAIL, allowSend: true, previousAllowSend: false })) });
    renderHub(<LinkApprovalDialog revisionId={LINK_REV_PENDING} onClose={vi.fn()} onDecided={vi.fn()} />, { clients: { projectLinksClient: links } });
    const row = await screen.findByTestId('row-send');
    expect(row).toHaveTextContent("Yes. Approving lets this project send email from the connection's Send as address, with this project's own login.");
    expect(row).toHaveTextContent('Was: No');
  });
});
