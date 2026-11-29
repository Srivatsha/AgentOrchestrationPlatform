/**
 * File: EmailSentSummary.tsx
 * Added 2026-11-29 (build-send-email-step). The run page's step detail for a Send email step (`email.send`): the email as it was
 * sent, with a "Sent" badge, or a "Not sent" badge with the plain reason. The output is recognised by its shape (a boolean `sent`
 * with `messageId` and `recipientCount`), so no node type is passed in, like ReadTableSummary.
 *   * Sent: From, To, Cc, Bcc (when present), Reply to (when present), Subject, Format, Attached (name and size, or None), the body
 *     as text, Sent at, Message id and Login used. A body the Platform cut shows "The message was shortened."
 *   * Not sent: the step's plain reason (`error`) and its code (`errorCode`), the recipient count that was attempted, and the
 *     sentence that a failed send is never retried automatically.
 * Everything is rendered as PLAIN TEXT only: React text nodes inside a pre-wrapped block, never HTML and never a link. An HTML
 * body therefore shows its markup as typed, never as a live page, and an address or subject that looks like markup is inert.
 */

/** The email as the Runner recorded it after a successful send. */
export interface SentEmail {
  readonly from: string;
  readonly to: readonly string[];
  readonly cc: readonly string[];
  readonly bcc: readonly string[];
  readonly replyTo: string | null;
  readonly subject: string;
  readonly format: string;
  readonly body: string;
  readonly bodyTruncated: boolean;
  readonly attachment: { readonly name: string; readonly sizeBytes: number } | null;
  readonly sentAt: string | null;
  readonly login: string | null;
}

/** A parsed Send email output. */
export type EmailStepResult =
  | { readonly kind: 'sent'; readonly messageId: string | null; readonly recipientCount: number; readonly email: SentEmail | null }
  | { readonly kind: 'failed'; readonly recipientCount: number | null; readonly error: string; readonly errorCode: string | null };

/** Keeps the strings of an unknown array. */
function strings(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string') : [];
}

/**
 * Reads a Send email output out of a step's output text.
 * @param output The step output text (redacted JSON), or null.
 * @param shortened True when the Gateway cut the text; it is then not valid JSON and is never read.
 * @returns A sent or failed result, or null when the text is absent, shortened, not JSON, or not shaped like a Send email output.
 * @remarks Steps: refuse absent or shortened text; parse; require a boolean `sent` together with a `messageId` member or a numeric `recipientCount`; `sent` true reads the `email` object defensively (missing members become empty), `sent` false reads `error` and `errorCode`.
 */
export function parseEmailOutput(output: string | null, shortened: boolean): EmailStepResult | null {
  if (output === null || shortened) return null;
  let value: unknown;
  try {
    value = JSON.parse(output);
  } catch {
    return null;
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const root = value as Record<string, unknown>;
  if (typeof root.sent !== 'boolean' || !('messageId' in root || typeof root.recipientCount === 'number')) return null;
  const recipientCount = typeof root.recipientCount === 'number' ? root.recipientCount : null;
  if (!root.sent) {
    return { kind: 'failed', recipientCount, error: typeof root.error === 'string' && root.error !== '' ? root.error : 'The email was not sent.', errorCode: typeof root.errorCode === 'string' ? root.errorCode : null };
  }
  let email: SentEmail | null = null;
  if (typeof root.email === 'object' && root.email !== null && !Array.isArray(root.email)) {
    const e = root.email as Record<string, unknown>;
    const a = typeof e.attachment === 'object' && e.attachment !== null ? (e.attachment as Record<string, unknown>) : null;
    email = {
      from: typeof e.from === 'string' ? e.from : '',
      to: strings(e.to),
      cc: strings(e.cc),
      bcc: strings(e.bcc),
      replyTo: typeof e.replyTo === 'string' && e.replyTo !== '' ? e.replyTo : null,
      subject: typeof e.subject === 'string' ? e.subject : '',
      format: typeof e.format === 'string' ? e.format : 'plain',
      body: typeof e.body === 'string' ? e.body : '',
      bodyTruncated: e.bodyTruncated === true,
      attachment: a && typeof a.name === 'string' ? { name: a.name, sizeBytes: typeof a.sizeBytes === 'number' ? a.sizeBytes : 0 } : null,
      sentAt: typeof e.sentAt === 'string' ? e.sentAt : null,
      login: typeof e.login === 'string' && e.login !== '' ? e.login : null,
    };
  }
  return { kind: 'sent', messageId: typeof root.messageId === 'string' && root.messageId !== '' ? root.messageId : null, recipientCount: recipientCount ?? 0, email };
}

/**
 * Words a file size.
 * @param bytes The size in bytes.
 * @returns "812 bytes", "48 KB" or "2.4 MB".
 */
export function fileSizeText(bytes: number): string {
  if (bytes < 1024) return `${bytes} bytes`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/** "13 Nov 2026, 10:04:12" style text for an ISO instant, or an em dash. */
function when(iso: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

/** One labelled line of the email. */
function Line({ label, children, testId }: { label: string; children: React.ReactNode; testId: string }) {
  return (
    <div className="grid grid-cols-[7rem,1fr] gap-x-3" data-testid={testId}>
      <dt className="text-ink-soft">{label}</dt>
      <dd className="min-w-0 break-words text-ink">{children}</dd>
    </div>
  );
}

/**
 * The Send email step's section of the step details.
 * @param props The parsed output.
 * @returns A group with a Sent or Not sent badge and the email as sent, or the plain reason it was not.
 * @remarks Steps: a failed result shows the "Not sent" badge, the reason, its code and the no-retry sentence; a sent result shows the badge and each line of the recorded email; the body is plain text in a wrapped block, and a recorded HTML body is labelled as HTML source shown as text.
 */
export function EmailSentSummary({ result }: { result: EmailStepResult }) {
  if (result.kind === 'failed') {
    return (
      <section className="flex flex-col gap-1" data-testid="email-summary" data-state="failed">
        <h4 className="flex items-center gap-2 text-xs font-medium uppercase tracking-wide text-ink-soft">
          Email
          <span className="rounded-sm bg-danger-tint px-1.5 py-0.5 text-xs font-semibold normal-case text-danger" data-testid="email-badge">
            Not sent
          </span>
        </h4>
        <p className="text-ink" data-testid="email-error">
          {result.error}
          {result.errorCode && (
            <span className="ml-2 font-mono text-xs text-ink-muted" data-testid="email-error-code">
              {result.errorCode}
            </span>
          )}
        </p>
        {result.recipientCount !== null && <p className="text-xs text-ink-muted">{`${result.recipientCount} recipient${result.recipientCount === 1 ? '' : 's'} were to receive it.`}</p>}
        <p className="text-xs text-ink-muted">A failed send is never retried automatically, so nobody receives the same email twice.</p>
      </section>
    );
  }
  const e = result.email;
  return (
    <section className="flex flex-col gap-1" data-testid="email-summary" data-state="sent">
      <h4 className="flex items-center gap-2 text-xs font-medium uppercase tracking-wide text-ink-soft">
        Email
        <span className="rounded-sm bg-success-tint px-1.5 py-0.5 text-xs font-semibold normal-case text-ink" data-testid="email-badge">
          Sent
        </span>
      </h4>
      {e ? (
        <dl className="flex flex-col gap-0.5 rounded-md border border-line px-3 py-2">
          <Line label="From" testId="email-from">{e.from}</Line>
          <Line label="To" testId="email-to">{e.to.join('; ')}</Line>
          {e.cc.length > 0 && <Line label="Cc" testId="email-cc">{e.cc.join('; ')}</Line>}
          {e.bcc.length > 0 && <Line label="Bcc" testId="email-bcc">{e.bcc.join('; ')}</Line>}
          {e.replyTo && <Line label="Reply to" testId="email-reply-to">{e.replyTo}</Line>}
          <Line label="Subject" testId="email-subject">{e.subject}</Line>
          <Line label="Attached" testId="email-attachment">{e.attachment ? `${e.attachment.name} (${fileSizeText(e.attachment.sizeBytes)})` : 'None'}</Line>
          <Line label="Sent at" testId="email-sent-at">{when(e.sentAt)}</Line>
          <Line label="Message id" testId="email-message-id"><span className="font-mono text-xs">{result.messageId ?? '—'}</span></Line>
          <Line label="Login used" testId="email-login">{e.login ?? '—'}</Line>
          <div className="mt-1 flex flex-col gap-1" data-testid="email-body-block">
            <dt className="text-ink-soft">{e.format === 'html' ? 'Message (HTML source, shown as text)' : 'Message'}</dt>
            <dd>
              <pre className="max-h-48 overflow-auto whitespace-pre-wrap break-words rounded-sm bg-surface-2 p-2 text-xs text-ink" data-testid="email-body">
                {e.body}
              </pre>
              {e.bodyTruncated && (
                <p className="text-xs text-ink-muted" data-testid="email-body-shortened">
                  The message was shortened here. The email that was sent holds all of it.
                </p>
              )}
            </dd>
          </div>
        </dl>
      ) : (
        <p className="text-ink-soft" data-testid="email-no-record">
          {`Sent to ${result.recipientCount} recipient${result.recipientCount === 1 ? '' : 's'}. The copy of the email was not recorded for this run.`}
        </p>
      )}
    </section>
  );
}
