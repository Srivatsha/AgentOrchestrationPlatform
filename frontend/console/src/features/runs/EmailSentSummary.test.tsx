/**
 * File: EmailSentSummary.test.tsx
 * Added 2026-11-29 (build-send-email-step). Tests the run page's Send email step detail: the output parser (a sent output with the
 * recorded email, a failed output with its plain reason and code, and refusal of shortened, non-JSON and other outputs), the email as
 * sent (From, To, Subject, Attached name and size, body, Sent at, Message id, Login used) with its Sent badge, Cc, Bcc and Reply to
 * only when present, the Not sent state, an HTML body shown as inert text and never as live markup, and the step drawer showing it
 * from the step details route with a faked client (never the network).
 */
import { describe, expect, it, vi } from 'vitest';
import { act, render, screen, within } from '@testing-library/react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IRunStepDetailsClient } from '@/shared/api/IRunStepDetailsClient';
import { makeStepDetails } from '@/shared/test/runFixtures';
import { EmailSentSummary, fileSizeText, parseEmailOutput } from './EmailSentSummary';
import { StepDetailsSections } from './StepDetailsSections';

const SENT_EMAIL = {
  from: 'ap-team@example.com',
  to: ['vendor@example.com', 'requester@example.com'],
  cc: [],
  bcc: [],
  replyTo: null,
  subject: 'Invoice exceptions for November',
  format: 'plain',
  body: 'The exception report is attached.',
  bodyTruncated: false,
  attachment: { name: 'report.xlsx', sizeBytes: 48 * 1024 },
  sentAt: '2026-11-29T10:04:12Z',
  login: 'AP mailbox login',
};
const sentOutput = (email: Record<string, unknown> = SENT_EMAIL) => JSON.stringify({ sent: true, messageId: '<abc@example.com>', recipientCount: 2, error: null, email });
const FAILED_OUTPUT = JSON.stringify({ sent: false, messageId: null, recipientCount: 2, error: 'The mail server refused the message.', errorCode: 'SEND_REFUSED' });

describe('parseEmailOutput', () => {
  it('reads a sent output and a failed output', () => {
    const sent = parseEmailOutput(sentOutput(), false);
    expect(sent).toMatchObject({ kind: 'sent', messageId: '<abc@example.com>', recipientCount: 2 });
    expect(sent?.kind === 'sent' && sent.email?.attachment).toEqual({ name: 'report.xlsx', sizeBytes: 49152 });
    expect(parseEmailOutput(FAILED_OUTPUT, false)).toEqual({ kind: 'failed', recipientCount: 2, error: 'The mail server refused the message.', errorCode: 'SEND_REFUSED' });
  });

  it('refuses a shortened, absent, non-JSON or differently shaped output', () => {
    expect(parseEmailOutput(sentOutput(), true)).toBeNull();
    expect(parseEmailOutput(null, false)).toBeNull();
    expect(parseEmailOutput('not json', false)).toBeNull();
    expect(parseEmailOutput('{"sent":"yes"}', false)).toBeNull();
    expect(parseEmailOutput('{"statusCode":200,"body":""}', false)).toBeNull();
  });

  it('words file sizes', () => {
    expect(fileSizeText(812)).toBe('812 bytes');
    expect(fileSizeText(48 * 1024)).toBe('48 KB');
    expect(fileSizeText(2.4 * 1024 * 1024)).toBe('2.4 MB');
  });
});

describe('EmailSentSummary', () => {
  it('shows the email as sent with the Sent badge', () => {
    render(<EmailSentSummary result={parseEmailOutput(sentOutput(), false)!} />);
    expect(screen.getByTestId('email-badge')).toHaveTextContent('Sent');
    expect(screen.getByTestId('email-from')).toHaveTextContent('ap-team@example.com');
    expect(screen.getByTestId('email-to')).toHaveTextContent('vendor@example.com; requester@example.com');
    expect(screen.getByTestId('email-subject')).toHaveTextContent('Invoice exceptions for November');
    expect(screen.getByTestId('email-attachment')).toHaveTextContent('report.xlsx (48 KB)');
    expect(screen.getByTestId('email-message-id')).toHaveTextContent('<abc@example.com>');
    expect(screen.getByTestId('email-login')).toHaveTextContent('AP mailbox login');
    expect(screen.getByTestId('email-body')).toHaveTextContent('The exception report is attached.');
    expect(screen.getByTestId('email-sent-at')).not.toHaveTextContent('—');
    expect(screen.queryByTestId('email-cc')).toBeNull();
    expect(screen.queryByTestId('email-bcc')).toBeNull();
    expect(screen.queryByTestId('email-reply-to')).toBeNull();
  });

  it('shows Cc, Bcc and Reply to when present and None when nothing is attached', () => {
    render(<EmailSentSummary result={parseEmailOutput(sentOutput({ ...SENT_EMAIL, cc: ['a@example.com'], bcc: ['b@example.com'], replyTo: 'reply@example.com', attachment: null }), false)!} />);
    expect(screen.getByTestId('email-cc')).toHaveTextContent('a@example.com');
    expect(screen.getByTestId('email-bcc')).toHaveTextContent('b@example.com');
    expect(screen.getByTestId('email-reply-to')).toHaveTextContent('reply@example.com');
    expect(screen.getByTestId('email-attachment')).toHaveTextContent('None');
  });

  it('shows an HTML body as inert text, never as live markup', () => {
    const html = '<p onclick="steal()">Hello</p><script>alert(1)</script><img src=x onerror=alert(1)>';
    const { container } = render(<EmailSentSummary result={parseEmailOutput(sentOutput({ ...SENT_EMAIL, format: 'html', body: html, subject: '<b>bold</b>' }), false)!} />);
    expect(screen.getByTestId('email-body')).toHaveTextContent(html);
    expect(screen.getByTestId('email-body-block')).toHaveTextContent('HTML source, shown as text');
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('p[onclick]')).toBeNull();
    expect(screen.getByTestId('email-subject')).toHaveTextContent('<b>bold</b>');
    expect(container.querySelector('b')).toBeNull();
  });

  it('says when the body was shortened, and when the copy was not recorded', () => {
    const { unmount } = render(<EmailSentSummary result={parseEmailOutput(sentOutput({ ...SENT_EMAIL, bodyTruncated: true }), false)!} />);
    expect(screen.getByTestId('email-body-shortened')).toBeInTheDocument();
    unmount();
    render(<EmailSentSummary result={parseEmailOutput(JSON.stringify({ sent: true, messageId: 'x', recipientCount: 1 }), false)!} />);
    expect(screen.getByTestId('email-no-record')).toHaveTextContent('Sent to 1 recipient.');
  });

  it('shows the Not sent state with the plain reason, its code and the no-retry sentence', () => {
    render(<EmailSentSummary result={parseEmailOutput(FAILED_OUTPUT, false)!} />);
    expect(screen.getByTestId('email-badge')).toHaveTextContent('Not sent');
    expect(screen.getByTestId('email-error')).toHaveTextContent('The mail server refused the message.');
    expect(screen.getByTestId('email-error-code')).toHaveTextContent('SEND_REFUSED');
    expect(screen.getByTestId('email-summary')).toHaveTextContent('never retried automatically');
    expect(screen.queryByTestId('email-from')).toBeNull();
  });
});

describe('step drawer', () => {
  /** Renders the drawer sections over a client that returns one step. */
  async function show(output: string | null) {
    const client = { getStepDetails: vi.fn(async () => makeStepDetails({ nodeType: 'email.send', output })) } satisfies IRunStepDetailsClient;
    render(
      <ClientProvider clients={{ runStepDetailsClient: client }}>
        <StepDetailsSections runId="r1" nodeId="mail" visit={1} />
      </ClientProvider>,
    );
    await act(async () => {
      await Promise.resolve();
    });
  }

  it('shows the email beside the raw output for a Send email step', async () => {
    await show(sentOutput());
    const summary = await screen.findByTestId('email-summary');
    expect(within(summary).getByTestId('email-badge')).toHaveTextContent('Sent');
    expect(screen.getByTestId('drawer-step-output')).toBeInTheDocument();
  });

  it('shows nothing extra for another step output', async () => {
    await show('{"ok":true}');
    await screen.findByTestId('drawer-step-output');
    expect(screen.queryByTestId('email-summary')).toBeNull();
  });
});
