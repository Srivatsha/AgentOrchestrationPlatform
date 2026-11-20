/**
 * File: QueueItemEmailView.tsx
 * Added 2026-11-20 (build-email-intake; threat model controls EI-C17 and EI-C40). Shows the content of a queue item or run input
 * whose payload is an email (`source: "email"`) as PLAIN TEXT: from, subject, received time, body text, the stored attachments
 * (each with a download through the existing artifact content route), the refused attachments with their reasons, an
 * "untrusted content" note, a possible-duplicate badge and the sender-authentication badge. Everything in the payload came from a
 * stranger, so it is only ever drawn as React text: there is no `dangerouslySetInnerHTML`, no anchor built from message content,
 * no auto-linking of addresses or URLs, and no image or style from the message. The sender-authentication verdicts are shown as
 * data the receiving mail server reported (an unknown sender is never shown as a good sign). `parseEmailPayload` reads the JSON
 * defensively: unknown shapes give null, and every field is coerced to text or a number before it is drawn.
 */
import { useState } from 'react';
import { saveBlob } from '@/features/agent-hub/connectors/saveFile';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import { useClients } from '@/shared/api/ClientProvider';
import { Alert, Button } from '@/shared/ui';

/** A stored attachment as the payload lists it. */
export interface EmailAttachment {
  artifactId: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  sha256: string;
}

/** A refused attachment as the payload lists it. */
export interface RefusedAttachment {
  fileName: string;
  reason: string;
  sizeBytes: number;
}

/** The email payload (schemaVersion 1), every field already coerced to text, a number or a flag. */
export interface EmailPayload {
  fromAddress: string;
  fromDomain: string;
  subject: string;
  receivedAt: string;
  bodyText: string;
  bodyTruncated: boolean;
  bodyFromHtml: boolean;
  possibleDuplicate: boolean;
  auth: { status: string; dmarc: string | null; spf: string | null; dkim: string | null };
  attachments: EmailAttachment[];
  refusedAttachments: RefusedAttachment[];
}

/** A text member, or an empty string for anything else (an object is never turned into markup or "[object Object]"). */
function text(v: unknown): string {
  return typeof v === 'string' ? v : typeof v === 'number' || typeof v === 'boolean' ? String(v) : '';
}

/** A number member, or 0. */
function num(v: unknown): number {
  return typeof v === 'number' && Number.isFinite(v) ? v : 0;
}

/** A text member, or null. */
function textOrNull(v: unknown): string | null {
  return typeof v === 'string' && v !== '' ? v : null;
}

/** The shape of a GUID, the only artifact id the download button accepts. */
const GUID = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;

/**
 * Reads an email payload.
 * @param content The payload as JSON text, or an already parsed object.
 * @returns The coerced payload, or null when the content is not an email payload (not JSON, not an object, or `source` is not "email").
 * @remarks Steps: parse text with JSON.parse (a failure gives null); require an object with source "email"; copy each known member through a coercion that keeps only text, numbers and flags; unknown members are dropped.
 */
export function parseEmailPayload(content: unknown): EmailPayload | null {
  let value: unknown = content;
  if (typeof content === 'string') {
    try {
      value = JSON.parse(content);
    } catch {
      return null;
    }
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const o = value as Record<string, unknown>;
  if (o.source !== 'email') return null;
  const from = typeof o.from === 'object' && o.from !== null ? (o.from as Record<string, unknown>) : {};
  const auth = typeof o.senderAuthentication === 'object' && o.senderAuthentication !== null ? (o.senderAuthentication as Record<string, unknown>) : {};
  const list = (v: unknown): Record<string, unknown>[] => (Array.isArray(v) ? v.filter((x): x is Record<string, unknown> => typeof x === 'object' && x !== null) : []);
  return {
    fromAddress: text(from.address),
    fromDomain: text(from.domain),
    subject: text(o.subject),
    receivedAt: text(o.receivedAt),
    bodyText: text(o.bodyText),
    bodyTruncated: o.bodyTruncated === true,
    bodyFromHtml: o.bodyFromHtml === true,
    possibleDuplicate: o.possibleDuplicate === true,
    auth: { status: text(auth.status) || 'unknown', dmarc: textOrNull(auth.dmarc), spf: textOrNull(auth.spf), dkim: textOrNull(auth.dkim) },
    attachments: list(o.attachments).map((a) => ({ artifactId: text(a.artifactId), fileName: text(a.fileName), contentType: text(a.contentType), sizeBytes: num(a.sizeBytes), sha256: text(a.sha256) })),
    refusedAttachments: list(o.refusedAttachments).map((a) => ({ fileName: text(a.fileName), reason: text(a.reason), sizeBytes: num(a.sizeBytes) })),
  };
}

/** Plain words for the attachment refusal codes. */
const REFUSAL_WORDS: Record<string, string> = {
  TYPE_NOT_ALLOWED: 'This kind of file is not allowed.',
  TYPE_MISMATCH: 'The file name, declared type and actual content disagree.',
  ATTACHMENT_TOO_LARGE: 'The file is larger than the size limit.',
  TOO_MANY_ATTACHMENTS: 'The message had more attachments than are kept.',
  MACRO_WORKBOOK: 'The workbook contains macros.',
  ARCHIVE_REFUSED: 'The workbook could not be checked safely.',
  CALENDAR_IGNORED: 'Calendar invitations are not kept.',
  TNEF_NOT_SUPPORTED: 'Outlook winmail.dat files are not supported.',
  EMBEDDED_MESSAGE: 'Embedded messages are not kept.',
  SMIME_NOT_SUPPORTED: 'Signed or encrypted parts are not supported.',
  STORE_FAILED: 'The file could not be stored.',
};

/**
 * Words an attachment refusal code.
 * @param code The payload's `reason`.
 * @returns A sentence; an unknown code gets a neutral one.
 */
export function describeRefusal(code: string): string {
  return REFUSAL_WORDS[code] ?? 'The file was refused.';
}

/** The file extension a download is named with, by the canonical content type (never from the message's file name). */
function extensionFor(contentType: string): string {
  const map: Record<string, string> = { 'application/pdf': 'pdf', 'image/png': 'png', 'image/jpeg': 'jpg', 'image/tiff': 'tif', 'text/csv': 'csv', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': 'xlsx' };
  return map[contentType] ?? 'bin';
}

/** Words a size. */
function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MiB`;
}

/**
 * A download button for one stored attachment.
 * @param props The artifact id and the content type.
 * @returns A Download button (or a muted note without `artifacts.download`, or nothing for an id that is not a GUID) with its own failure line.
 * @remarks Steps: the file is named from its artifact id and canonical type, never from the message's file name; the download goes through the existing artifact content route; a failure is worded and does not say whether the file is missing or not yours.
 */
function AttachmentDownload({ artifactId, contentType }: { artifactId: string; contentType: string }) {
  const { artifactClient } = useClients();
  const allowed = useHasPermission(PERMISSIONS.artifactsDownload);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  if (!GUID.test(artifactId)) return null;
  if (!allowed) return <span className="text-xs text-ink-muted">Downloading needs permission to download artifacts.</span>;

  /** Fetches and saves the attachment. */
  async function download() {
    setBusy(true);
    setProblem(null);
    try {
      saveBlob(`attachment-${artifactId}.${extensionFor(contentType)}`, await artifactClient.download(artifactId));
    } catch (e) {
      setProblem(e instanceof ApiError && e.kind === 'forbidden' ? 'You do not have permission to download artifacts.' : 'The download failed or the file is not available. Nothing was saved.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <Button size="sm" disabled={busy} aria-label={`Download attachment ${artifactId}`} onClick={() => void download()}>
        {busy ? 'Downloading…' : 'Download'}
      </Button>
      {problem && (
        <span role="alert" className="text-xs text-danger">
          {problem}
        </span>
      )}
    </span>
  );
}

/**
 * The sender-authentication line.
 * @param props The verdicts.
 * @returns A neutral badge: the receiving server's verdicts as text, or "not verified".
 */
function SenderAuthBadge({ auth }: { auth: EmailPayload['auth'] }) {
  if (auth.status !== 'trusted') {
    return (
      <span className="inline-flex rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs font-medium text-ink-muted" data-testid="sender-auth">
        Sender not verified
      </span>
    );
  }
  const parts = [auth.dmarc ? `DMARC ${auth.dmarc}` : null, auth.spf ? `SPF ${auth.spf}` : null, auth.dkim ? `DKIM ${auth.dkim}` : null].filter(Boolean);
  return (
    <span className="inline-flex rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs font-medium text-ink-soft" data-testid="sender-auth">
      {`Reported by the receiving mail server: ${parts.length > 0 ? parts.join(', ') : 'no verdicts'}`}
    </span>
  );
}

/**
 * Shows an email payload as plain text.
 * @param props `payload`: the payload as JSON text or an object (the queue item content or the run input).
 * @returns Nothing when the payload is not an email; otherwise the headline facts, the body as preformatted text, the attachments and the refused attachments.
 * @remarks
 * Steps:
 * 1. Parse defensively; anything that is not `source: "email"` renders nothing, so the caller's normal view stays.
 * 2. Show the "untrusted content" note first, then from, subject, received, the badges.
 * 3. Show the body in a preformatted block (`whitespace-pre-wrap`), with a note when it was cut or taken from HTML.
 * 4. List the stored attachments with a Download each, and the refused ones with their reasons in words. All of it is React text.
 */
export function QueueItemEmailView({ payload }: { payload: unknown }) {
  const mail = parseEmailPayload(payload);
  if (!mail) return null;
  return (
    <section aria-label="Email" className="flex flex-col gap-3 rounded-md border border-line bg-surface p-3" data-testid="queue-item-email">
      <Alert tone="warning" title="Untrusted content">
        This text came from an email sender. It is shown as plain text and is never run, opened or followed. Treat everything here, including who it says it is from, as unverified.
      </Alert>
      <div className="flex flex-wrap items-center gap-2">
        {mail.possibleDuplicate && (
          <span className="inline-flex rounded-sm bg-warning-tint px-1.5 py-0.5 text-xs font-medium text-warning" data-testid="possible-duplicate">
            Possible duplicate
          </span>
        )}
        <SenderAuthBadge auth={mail.auth} />
      </div>
      <dl className="grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-[8rem_1fr]">
        <dt className="text-ink-soft">From</dt>
        <dd className="break-all text-ink" data-testid="email-from">
          {mail.fromAddress || '—'}
        </dd>
        <dt className="text-ink-soft">Subject</dt>
        <dd className="break-words text-ink" data-testid="email-subject">
          {mail.subject || '—'}
        </dd>
        <dt className="text-ink-soft">Received</dt>
        <dd className="text-ink">{mail.receivedAt ? new Date(mail.receivedAt).toLocaleString() : '—'}</dd>
      </dl>
      <div>
        <h3 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Message text</h3>
        <pre className="max-h-96 overflow-auto whitespace-pre-wrap break-words rounded-md border border-line bg-bg p-3 font-mono text-xs text-ink" data-testid="email-body">
          {mail.bodyText || '(no text)'}
        </pre>
        {(mail.bodyTruncated || mail.bodyFromHtml) && (
          <p className="mt-1 text-xs text-ink-muted">
            {[mail.bodyTruncated ? 'The text was cut at the length limit.' : null, mail.bodyFromHtml ? 'This message had no plain text, so the text was taken from its HTML with all formatting, images and links removed.' : null].filter(Boolean).join(' ')}
          </p>
        )}
      </div>
      <div>
        <h3 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Attachments kept</h3>
        {mail.attachments.length === 0 ? (
          <p className="text-sm text-ink-soft">None.</p>
        ) : (
          <ul className="flex flex-col gap-1" data-testid="email-attachments">
            {mail.attachments.map((a, index) => (
              <li key={`${a.artifactId}-${index}`} className="flex flex-wrap items-center gap-2 text-sm text-ink">
                <span className="break-all">{a.fileName || '(unnamed)'}</span>
                <span className="text-xs text-ink-muted">{`${a.contentType || 'unknown type'}, ${formatSize(a.sizeBytes)}`}</span>
                <AttachmentDownload artifactId={a.artifactId} contentType={a.contentType} />
              </li>
            ))}
          </ul>
        )}
      </div>
      {mail.refusedAttachments.length > 0 && (
        <div>
          <h3 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Attachments refused</h3>
          <ul className="flex flex-col gap-1" data-testid="email-refused">
            {mail.refusedAttachments.map((a, index) => (
              <li key={`${a.fileName}-${index}`} className="text-sm text-ink">
                <span className="break-all">{a.fileName || '(unnamed)'}</span>
                <span className="ml-2 text-xs text-ink-muted">{`${formatSize(a.sizeBytes)}: ${describeRefusal(a.reason)}`}</span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
