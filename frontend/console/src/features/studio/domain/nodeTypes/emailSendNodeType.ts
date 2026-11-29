// File: emailSendNodeType.ts
// The "email.send" node type ("Send email", build-send-email-step): sends one email, plain text or HTML, with an optional file of
// this run attached, through a mailbox connection that is approved for sending and that this project is linked to with the
// "Send email" permission. The workflow never holds a login: the Credential Broker issues the link's sign-in for this one send.
//   * ConnectionId is config (never bindable): the editor shows it as "Send from", picked by connection name, saved as the id.
//   * To, Subject, Body, Attachment, Cc, Bcc and ReplyTo are bindable inputs; Format (plain or html) is config.
//   * "If sending fails" is the existing ContinueOnFailure option. The type has no retry keys: a send is never retried, so no
//     email is ever sent twice.
//   * To, Cc and Bcc together may hold at most 100 addresses: a technical sanity bound, not a policy limit. Studio counts the
//     addresses typed as plain text; an item that is a binding is counted when the step runs.
// Property keys, types, defaults and allowed values match the Agent Runner's descriptor in nodeTypes.server.json exactly (the
// parity test compares them). Studio mirrors the server's promotion rule (ConnectionId, To and Subject required).

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { CONTINUE_ON_FAILURE_SCHEMA } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** Must match the Agent Runner's email.send executor node type. */
export const EMAIL_SEND_TYPE_ID = 'email.send';

/** The property keys, shared with the editor and tests so the spelling lives in one place. */
export const EMAIL_SEND_KEYS = {
  connection: 'ConnectionId',
  to: 'To',
  subject: 'Subject',
  body: 'Body',
  attachment: 'Attachment',
  cc: 'Cc',
  bcc: 'Bcc',
  replyTo: 'ReplyTo',
  format: 'Format',
  onFailure: 'ContinueOnFailure',
} as const;

/** The technical bound on addresses in To, Cc and Bcc together. */
export const EMAIL_MAX_RECIPIENTS = 100;

const schema: JsonSchema = {
  ConnectionId: {
    type: 'string',
    title: 'Send from',
    required: true,
    role: 'config',
    picker: 'email',
    requiredMessage: 'Choose the connection to send from.',
    description: 'Only a connection this project is linked to with the Send email permission is offered.',
  },
  To: {
    type: 'string',
    title: 'To',
    required: true,
    role: 'input',
    bindable: true,
    picker: 'emailOption',
    requiredMessage: 'Enter at least one address.',
    description: `Addresses or bindings separated by ";". To, Cc and Bcc together may hold at most ${EMAIL_MAX_RECIPIENTS} addresses (a technical bound, not a policy limit).`,
  },
  Subject: { type: 'string', title: 'Subject', required: true, role: 'input', bindable: true, picker: 'emailOption', requiredMessage: 'Enter a subject.', description: 'At most 998 characters after bindings, on one line.' },
  Body: { type: 'string', title: 'Message', role: 'input', bindable: true, multiline: true, picker: 'emailOption' },
  Attachment: { type: 'string', title: 'Attach file', role: 'input', bindable: true, quickPicks: 'file', picker: 'emailOption', description: 'Optional: one file that belongs to this run, at most 10 MB.' },
  Cc: { type: 'string', title: 'Cc', role: 'input', bindable: true, picker: 'emailOption' },
  Bcc: { type: 'string', title: 'Bcc', role: 'input', bindable: true, picker: 'emailOption' },
  ReplyTo: { type: 'string', title: 'Reply to', role: 'input', bindable: true, picker: 'emailOption' },
  Format: { type: 'enum', title: 'Format', default: 'plain', role: 'config', enumValues: ['plain', 'html'], picker: 'emailOption', description: 'Plain text, or HTML (cleaned before it is sent, with a plain-text version added).' },
  ...CONTINUE_ON_FAILURE_SCHEMA,
};

/** What a Send email step produces (the exact names the Agent Runner emits). */
const outputSchema: JsonSchema = {
  sent: { type: 'boolean', title: 'Sent (true when the mail server accepted the message)', role: 'output' },
  messageId: { type: 'string', title: 'Message id', role: 'output' },
  recipientCount: { type: 'number', title: 'Recipient count', role: 'output' },
  error: { type: 'string', title: 'Error (why it was not sent)', role: 'output' },
};

/**
 * Counts the addresses typed as plain text in a ";" separated list.
 * @param text The property value.
 * @returns How many non-empty items hold no binding. An item that is a binding is not counted: it is known only when the step runs.
 */
export function plainAddressCount(text: string | undefined): number {
  return (text ?? '')
    .split(';')
    .map((s) => s.trim())
    .filter((s) => s !== '' && !s.includes('{{')).length;
}

/**
 * The canvas sub-label of a Send email node.
 * @param node The node.
 * @returns "Sends one email" until a subject is set; then the subject text, shortened.
 */
export function emailSendSubLabel(node: GraphNode): string {
  const subject = (node.properties.Subject ?? '').trim();
  if (subject === '') return 'Sends one email';
  return subject.length > 40 ? `${subject.slice(0, 37)}...` : subject;
}

/** The "email.send" node type definition. */
export const emailSendNodeType: INodeTypeDefinition = {
  typeId: EMAIL_SEND_TYPE_ID,
  category: 'action',
  displayName: 'Send email',
  paletteGroup: 'Actions',
  glyph: 'mail',
  subLabel: 'Sends one email',
  /** Offers the dynamic canvas sub-label (the subject). */
  subLabelFor: emailSendSubLabel,
  /** Exposes the form fields to the property editor. */
  getPropertySchema: () => schema,
  /** Documents sent, messageId, recipientCount and error as this node's output. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates an email.send node.
   *
   * Steps:
   * 1. Generic schema check: ConnectionId, To and Subject required (the server's promotion rule), Format and the failure option within their allowed sets.
   * 2. To, Cc and Bcc together hold at most 100 plain-text addresses: EMAIL_TOO_MANY_RECIPIENTS (items that are bindings are counted when the step runs).
   * 3. A literal Subject has no line break and is at most 998 characters: EMAIL_SUBJECT_INVALID.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, EMAIL_SEND_TYPE_ID);
    const p = node.properties;
    const total = plainAddressCount(p.To) + plainAddressCount(p.Cc) + plainAddressCount(p.Bcc);
    if (total > EMAIL_MAX_RECIPIENTS) {
      issues.push({ severity: 'blocking', code: 'EMAIL_TOO_MANY_RECIPIENTS', message: `Send email "${node.nodeId}" lists ${total} addresses; To, Cc and Bcc together may hold at most ${EMAIL_MAX_RECIPIENTS}.`, nodeId: node.nodeId });
    }
    const subject = p.Subject ?? '';
    if (!subject.includes('{{') && (subject.length > 998 || /[\r\n]/.test(subject))) {
      issues.push({ severity: 'blocking', code: 'EMAIL_SUBJECT_INVALID', message: `Send email "${node.nodeId}": the subject must be on one line and at most 998 characters.`, nodeId: node.nodeId });
    }
    return issues;
  },
};
