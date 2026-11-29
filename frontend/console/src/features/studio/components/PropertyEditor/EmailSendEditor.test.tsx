/**
 * File: EmailSendEditor.test.tsx
 * Added 2026-11-29 (build-send-email-step). Tests the Send email step panel with the real node type: Send from lists only the
 * mailbox connections the project is linked to with sending allowed (Approved or change waiting, allowSend true) by name and
 * saves the id; the required messages; To, Subject and Message with Insert binding; Attach file None clears the value; the folded
 * More options (closed by default) with Cc and Bcc, Reply to, Format and If sending fails storing the descriptor's words; the
 * 100-address hint and warning; the Studio validation that mirrors the server's promotion rule; and the output list. A stateful
 * wrapper keeps the node's properties like the real editor, and the links client is a fake of the interface (no network).
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useState } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { fakeLinksClient, linkRow, projectSideRow } from '@/shared/test/projectLinksFixtures';
import type { ProjectSideLinkRow } from '@/shared/api/IProjectLinksClient';
import type { GraphNode } from '../../domain/types';
import { emailSendNodeType, plainAddressCount } from '../../domain/nodeTypes/emailSendNodeType';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { NodePropertyEditor } from './NodePropertyEditor';

const registry = buildNodeTypeRegistry(['HttpApi']);
const mailbox = (id: string, name: string, over: Partial<ProjectSideLinkRow> = {}): ProjectSideLinkRow => projectSideRow({ connection: { id, name, typeKey: 'mailbox' }, allowSend: true, ...over });

/** The links of the project: two that can send (one waiting for a change), one read-only mailbox, one waiting first approval, one SQL. */
const LINKS: ProjectSideLinkRow[] = [
  mailbox('m-1', 'AP mailbox'),
  mailbox('m-2', 'Ops mailbox', { status: 'ChangeWaitingForApproval' }),
  mailbox('m-3', 'Read only mailbox', { allowSend: false }),
  mailbox('m-4', 'New mailbox', { status: 'WaitingForApproval' }),
  projectSideRow({ allowSend: true, linkId: linkRow().linkId + '9' }),
];

/** Renders the full property editor for a Send email node and exposes the stored properties. */
function Harness({ initial = {}, projectId = 'p-1', onChange }: { initial?: Record<string, string>; projectId?: string | null; onChange?: (p: Record<string, string>) => void }) {
  const [properties, setProperties] = useState<Record<string, string>>(initial);
  const node: GraphNode = { nodeId: 'mail', nodeType: 'email.send', properties };
  const links = fakeLinksClient({ listForProject: async () => LINKS });
  return (
    <ClientProvider clients={{ projectLinksClient: links }}>
      <NodePropertyEditor
        node={node}
        definition={emailSendNodeType}
        isStart={false}
        onPropertyChange={(k, v) => {
          const next = { ...properties, [k]: v };
          setProperties(next);
          onChange?.(next);
        }}
        onDisplayNameChange={() => {}}
        onSetAsStart={() => {}}
        onDelete={() => {}}
        graph={{ startNodeId: 'mail', nodes: [node], edges: [] }}
        registry={registry}
        projectId={projectId}
      />
    </ClientProvider>
  );
}

describe('Send email step panel', () => {
  it('offers only connections the project may send from, by name, and saves the id', async () => {
    let stored: Record<string, string> = {};
    render(<Harness onChange={(p) => (stored = p)} />);
    const select = screen.getByLabelText(/^Send from/);
    await waitFor(() => expect(within(select).getByRole('option', { name: 'AP mailbox' })).toBeInTheDocument());
    const names = within(select).getAllByRole('option').map((o) => o.textContent);
    expect(names).toEqual(['Choose a connection', 'AP mailbox', 'Ops mailbox']);
    fireEvent.change(select, { target: { value: 'm-2' } });
    expect(stored.ConnectionId).toBe('m-2');
  });

  it('says so when no connection can send, and warns about a saved connection the project may not use', async () => {
    render(<Harness initial={{ ConnectionId: 'gone' }} />);
    expect(await screen.findByTestId('email-connection-unavailable')).toHaveTextContent('not allowed to send');
    expect(screen.queryByTestId('email-no-connections')).toBeNull();
  });

  it('shows the required messages while Send from, To and Subject are empty', async () => {
    render(<Harness />);
    await screen.findByRole('option', { name: 'AP mailbox' });
    expect(screen.getByTestId('prop-mail-ConnectionId-required')).toBeInTheDocument();
    expect(screen.getByTestId('prop-mail-To-required')).toHaveTextContent('Enter at least one address.');
    expect(screen.getByTestId('prop-mail-Subject-required')).toBeInTheDocument();
  });

  it('keeps More options closed, with Cc, Bcc, Reply to, Format and If sending fails inside', () => {
    render(<Harness />);
    const more = screen.getByTestId('email-more-options') as HTMLDetailsElement;
    expect(more.open).toBe(false);
    expect(within(more).getByLabelText('Cc')).toBeInTheDocument();
    expect(within(more).getByLabelText('Bcc')).toBeInTheDocument();
    expect(within(more).getByLabelText('Reply to')).toBeInTheDocument();
    expect(within(more).getByLabelText('Format')).toBeInTheDocument();
    expect(within(more).getByText('Never retried automatically, so a person never gets the same email twice.')).toBeInTheDocument();
  });

  it('stores Format and If sending fails in the descriptor words', () => {
    let stored: Record<string, string> = {};
    render(<Harness onChange={(p) => (stored = p)} />);
    fireEvent.change(screen.getByLabelText('Format'), { target: { value: 'html' } });
    fireEvent.change(screen.getByLabelText('If sending fails'), { target: { value: 'true' } });
    expect(stored.Format).toBe('html');
    expect(stored.ContinueOnFailure).toBe('true');
    fireEvent.change(screen.getByLabelText('If sending fails'), { target: { value: 'false' } });
    expect(stored.ContinueOnFailure).toBe('false');
  });

  it('inserts a binding into the message, and Attach file None clears the file', () => {
    let stored: Record<string, string> = {};
    render(<Harness initial={{ Attachment: '{{input.attachments[0].artifactId}}' }} onChange={(p) => (stored = p)} />);
    expect(screen.getByLabelText('File')).toHaveValue('{{input.attachments[0].artifactId}}');
    fireEvent.change(screen.getByLabelText('Attach file'), { target: { value: 'none' } });
    expect(stored.Attachment).toBe('');
    expect(screen.queryByLabelText('File')).toBeNull();
    fireEvent.change(screen.getByLabelText('Message'), { target: { value: 'Hello ' } });
    expect(stored.Body).toBe('Hello ');
  });

  it('states the 100-address bound and warns above it', () => {
    const many = Array.from({ length: 101 }, (_, i) => `a${i}@example.com`).join('; ');
    render(<Harness initial={{ To: many }} />);
    expect(screen.getByText(/at most 100 addresses/)).toBeInTheDocument();
    expect(screen.getByTestId('email-too-many')).toHaveTextContent('101 addresses');
  });

  it('lists the four outputs', () => {
    render(<Harness />);
    const out = screen.getByTestId('node-property-output-section');
    for (const name of ['Sent', 'Message id', 'Recipient count', 'Error']) expect(within(out).getByText(new RegExp(`^${name}`))).toBeInTheDocument();
  });
});

describe('email.send validation', () => {
  const graph = { startNodeId: 'mail', nodes: [], edges: [] };
  const issues = (properties: Record<string, string>) => emailSendNodeType.validate({ nodeId: 'mail', nodeType: 'email.send', properties }, graph).map((i) => i.code);

  it('requires ConnectionId, To and Subject', () => {
    expect(issues({})).toEqual(['MISSING_REQUIRED_PROPERTY', 'MISSING_REQUIRED_PROPERTY', 'MISSING_REQUIRED_PROPERTY']);
    expect(issues({ ConnectionId: 'c', To: 'a@b.c', Subject: 's' })).toEqual([]);
  });

  it('refuses more than 100 plain addresses in To, Cc and Bcc together, and counts a binding as unknown', () => {
    const fifty = Array.from({ length: 50 }, (_, i) => `a${i}@x.io`).join(';');
    expect(issues({ ConnectionId: 'c', To: fifty, Cc: fifty, Bcc: 'z@x.io', Subject: 's' })).toEqual(['EMAIL_TOO_MANY_RECIPIENTS']);
    expect(plainAddressCount('a@x.io; {{input.who}}; ')).toBe(1);
  });

  it('refuses a literal subject with a line break', () => {
    expect(issues({ ConnectionId: 'c', To: 'a@b.c', Subject: 'a\nb' })).toEqual(['EMAIL_SUBJECT_INVALID']);
  });
});
