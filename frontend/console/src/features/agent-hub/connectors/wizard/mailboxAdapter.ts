/**
 * File: mailboxAdapter.ts
 * Added 2026-11-20 (build-email-intake). The Mailbox (email) adapter of the connection wizard. The Console offers IMAP only: the
 * protocol is not a field the user edits, because the card does not say whether Microsoft 365 (Graph) is available, and the
 * server refuses it with PROTOCOL_NOT_AVAILABLE unless the operator turned it on; the Details step says Microsoft 365 is coming
 * soon. The adapter shows the IMAP server, port and security (implicit TLS or STARTTLS only: there is no plaintext choice),
 * checks them with the same rules as the server (MailboxDetailsRules), maps them to the save body's `mailbox` block, maps a
 * stored record back to form values, and words the Review rows. There is no user name, password or token anywhere: the login is
 * the vault's, picked by scope NAME (target type Mailbox) in the form.
 * Updated 2026-11-29 (build-send-email-step): the adapter carries the optional "This connection can send email" block (SMTP server,
 * Port and security, Send as): `extraSection` draws it, `validate` checks it, `toDetails` adds the `send` member only when it is on,
 * `fromDetails` fills it, and Review says "Can send email as X through host:port". Sending is IMAP only.
 */
import type { MailboxDetails } from '@/shared/api/IIntakeClient';
import { MailboxSendBlock, SMTP_CHOICES, sendProblems } from './MailboxSendBlock';
import type { ConnectionTypeAdapter } from './typeAdapters';
import type { DetailsValues } from './wizardModel';

/** Words the security choice. */
export function securityText(security: string | null | undefined): string {
  return security === 'startTls' ? 'STARTTLS (the connection is upgraded to TLS before sign-in)' : 'Implicit TLS (encrypted from the first byte)';
}

/** The sentence under the Details form: what a mailbox connection does, and that Microsoft 365 is not available yet. */
export const MAILBOX_DETAILS_NOTE =
  'A mailbox connection lets the platform read one folder of an inbox over IMAP with TLS. After it stores a message, it marks the message on the server (a keyword, or a move to a folder) so it is handled once. Microsoft 365 is not available yet.';

/** The Mailbox adapter. */
export const mailboxAdapter: ConnectionTypeAdapter<MailboxDetails> = {
  engine: 'Mailbox',
  scopeTargetType: 'Mailbox',
  noScopeLabel: 'None (choose a login before Test)',
  detailFieldNames: ['server', 'port', 'security'],
  credentialNoun: 'mailbox login',
  detailsNote: MAILBOX_DETAILS_NOTE,
  hidesReads: true,
  reviewNote: {
    title: 'Intakes come after approval',
    text: 'Once a second person approves this connection, you can create an intake on its Email intake tab. An intake chooses the folder to watch, the filters and where each message goes (a queue or a workflow).',
  },

  /**
   * Says whether a field shows.
   * @param fieldName The form field.
   * @returns False for the protocol (IMAP is fixed) and the Microsoft 365 mailbox address; true for the rest.
   */
  isFieldVisible(fieldName) {
    return fieldName !== 'protocol' && fieldName !== 'mailboxAddress';
  },

  /**
   * Leaves labels unchanged.
   * @param _fieldName The form field.
   * @param label The schema's label.
   * @returns The label.
   */
  fieldLabel(_fieldName, label) {
    return label;
  },

  /**
   * Extra checks, the server's own rules for IMAP.
   * @param values The values.
   * @returns A problem for a missing or unusable server name, a port outside 1 to 65535 or a security value that is not one of the two.
   */
  validate(values) {
    const problems: Record<string, string> = {};
    const server = (values.server ?? '').trim();
    if (server === '') problems.server = 'The IMAP server is required.';
    else if (server.length > 253 || /[\s/\\@?#]/.test(server) || [...server].some((c) => c.charCodeAt(0) < 32)) problems.server = 'Use a host name or IP address only: no spaces, slashes, @ or credentials in it.';
    const port = (values.port ?? '').trim();
    if (port !== '' && (!Number.isInteger(Number(port)) || Number(port) < 1 || Number(port) > 65535)) problems.port = 'Port must be a whole number from 1 to 65535.';
    const security = (values.security ?? '').trim();
    if (security !== '' && security !== 'implicitTls' && security !== 'startTls') problems.security = 'Choose implicit TLS or STARTTLS. Plain connections are not allowed.';
    return { ...problems, ...sendProblems(values) };
  },

  /** The "This connection can send email" block, drawn under the IMAP fields. */
  extraSection: MailboxSendBlock,

  /**
   * Builds the typed details.
   * @param values The values.
   * @returns IMAP details; the port defaults to 993 and the security to implicit TLS. The `send` member is present only when "This connection can send email" is ticked.
   */
  toDetails(values) {
    const details: MailboxDetails = {
      protocol: 'imap',
      server: (values.server ?? '').trim(),
      port: Number((values.port ?? '').trim() || 993),
      security: (values.security ?? '').trim() || 'implicitTls',
      mailboxAddress: null,
    };
    if (values.sendEnabled === 'true') {
      const smtpPort = values.smtpPort || '587';
      details.send = { smtpServer: (values.smtpServer ?? '').trim(), smtpPort: Number(smtpPort), smtpSecurity: values.smtpSecurity || SMTP_CHOICES.find((c) => c.port === smtpPort)?.security || 'startTls', sendAs: (values.sendAs ?? '').trim() };
    }
    return details;
  },

  /**
   * Builds the save body's type-specific members.
   * @param values The values.
   * @returns The `mailbox` block; a mailbox has no Discover choice to save (folders belong to the intake).
   */
  toSaveBody(values) {
    return { mailbox: mailboxAdapter.toDetails(values) };
  },

  /**
   * Maps a stored record to form values.
   * @param d The details.
   * @returns Text values.
   */
  fromDetails(d) {
    const values: DetailsValues = { protocol: d.protocol, server: d.server ?? '', port: String(d.port ?? 993), security: d.security ?? 'implicitTls', mailboxAddress: d.mailboxAddress ?? '' };
    if (d.send) Object.assign(values, { sendEnabled: 'true', smtpServer: d.send.smtpServer, smtpPort: String(d.send.smtpPort), smtpSecurity: d.send.smtpSecurity, sendAs: d.send.sendAs });
    return values;
  },

  /**
   * The Review rows.
   * @param values The values.
   * @returns Protocol, server and port, and security in words.
   */
  reviewRows(values: DetailsValues) {
    const d = mailboxAdapter.toDetails(values);
    const rows: [string, string][] = [
      ['Protocol', 'IMAP over TLS'],
      ['Server', `${d.server}:${d.port}`],
      ['Security', securityText(d.security)],
    ];
    if (d.send) rows.push(['Sending', `Can send email as ${d.send.sendAs} through ${d.send.smtpServer}:${d.send.smtpPort}`]);
    return rows;
  },
};
