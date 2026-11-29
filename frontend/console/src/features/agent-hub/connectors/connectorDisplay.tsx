/**
 * File: connectorDisplay.tsx
 * Added 2026-11-18 (build-connector-framework). The small shared pieces of the connector definition and connection
 * views. Safe display (threat model C16): a definition's icon comes from a FIXED list of keys that map to icons
 * already in the Console, and any other key (a URL, an SVG, markup) renders the default icon; names and descriptions
 * are always rendered as React text children, never as HTML or Markdown. Also the status chip (a word, never colour
 * alone), the maker-checker message every publish and activate shares, and `describeFrameworkFailure`, which words the
 * failures that are particular to this chunk (maker-checker, import size, test limits, manifest errors).
 */
import type { ComponentType } from 'react';
import { ApiError } from '@/shared/api/errors';
import { Alert } from '@/shared/ui';
import { IconAgentHub, IconAssets, IconCode, IconInbox, IconModels, IconQueues, IconRelease, IconRuns, IconStudio } from '@/shared/ui/icons';
import { TONE_CLASSES, type BadgeTone } from '@/shared/ui/StatusBadgeRegistry';
import { describeCatalogFailure, type CatalogFailure } from '../publishErrors';

/** The sentence shown when the author tries to publish or activate their own work. */
export const MAKER_CHECKER_MESSAGE = 'Another person with publish rights must publish this version.';

/** The sentence shown when a legacy definition screen tries to change a definition the connection wizard owns (409 USE_CONNECTION_WIZARD). */
export const USE_CONNECTION_WIZARD_MESSAGE = "This definition belongs to a connection, so it cannot be changed here. Change it in that connection's wizard, or read it on the connection's Advanced tab.";

/** The same rule for a connection revision. */
export const MAKER_CHECKER_REVISION_MESSAGE = 'Another person with publish rights must activate this revision.';

/** The fixed icon keys the server accepts (C16). The list is the only source of an icon: a key outside it is not drawn. */
export const ICON_KEYS = ['http', 'api', 'database', 'file', 'cloud', 'mail', 'chat', 'calendar', 'code', 'generic'] as const;

/** One of the fixed icon keys. */
export type IconKey = (typeof ICON_KEYS)[number];

/** Which existing Console icon draws each fixed key. */
const ICON_FOR_KEY: Record<IconKey, ComponentType<{ size?: number }>> = {
  http: IconCode,
  api: IconAgentHub,
  database: IconAssets,
  file: IconInbox,
  cloud: IconRelease,
  mail: IconQueues,
  chat: IconStudio,
  calendar: IconRuns,
  code: IconCode,
  generic: IconModels,
};

/**
 * Tells whether a text is one of the fixed icon keys.
 * @param key Any text from the server.
 * @returns True only for a listed key (case sensitive, as the server stores them).
 */
export function isIconKey(key: string): key is IconKey {
  return (ICON_KEYS as readonly string[]).includes(key);
}

/**
 * Draws a definition's icon.
 * @param props The key from the server. Anything not in the fixed list falls back to `generic`.
 * @returns A decorative icon carrying `data-icon` with the key actually drawn.
 * @remarks Steps: check the key against the fixed list; pick the mapped icon or the default; never use the key as a URL, class or markup.
 */
export function ConnectorIcon({ iconKey, size = 18 }: { iconKey: string; size?: number }) {
  const used: IconKey = isIconKey(iconKey) ? iconKey : 'generic';
  const Icon = ICON_FOR_KEY[used];
  return (
    <span data-icon={used} className="inline-flex text-ink-soft">
      <Icon size={size} />
    </span>
  );
}

/** Tone of each version or revision status. */
const STATUS_TONE: Record<string, BadgeTone> = {
  Draft: 'warning',
  Published: 'success',
  Active: 'success',
  Deprecated: 'neutral',
  Superseded: 'neutral',
  Archived: 'neutral',
  Discarded: 'neutral',
};

/**
 * A status chip for a definition version, a connection revision or an archived item.
 * @param props The status word (any other word is shown neutral).
 * @returns A small labelled pill.
 */
export function FrameworkStatusChip({ status }: { status: string }) {
  return <span className={`inline-flex items-center rounded-sm px-2 py-0.5 text-xs font-medium ${TONE_CLASSES[STATUS_TONE[status] ?? 'neutral']}`}>{status}</span>;
}

/**
 * Formats an ISO instant for a table cell.
 * @param iso The instant, or null.
 * @returns Local date and time, or an em dash.
 */
export function formatWhen(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

/** A failure plus the per-path problems of a rejected manifest. */
export interface FrameworkFailure extends CatalogFailure {
  /** One line per invalid path the server listed (path and a masked message), empty for other failures. */
  readonly problems: readonly { path: string; message: string }[];
}

/** Plain wording of the stable validation codes of the SQL Server wizard (a code the map does not know keeps the server's own text). */
export const RELATIONAL_CODE_WORDS: Record<string, string> = {
  SERVER_INVALID: 'The server name is not valid. Use a host name or IP address with no path, port or credentials in it.',
  DATABASE_INVALID: 'The database name is not valid.',
  PORT_INVALID: 'The port must be a whole number from 1 to 65535.',
  ENCRYPT_MODE_INVALID: 'Choose Mandatory or Strict encryption (Optional is allowed in Development only).',
  COST_GUARD_INVALID: 'The query cost limit must be Default, Custom or Off.',
  COST_GUARD_LIMIT_INVALID: 'A custom cost limit must be a whole number from 1 to 10,000; Default and Off carry none.',
  LITERAL_SECRET: 'A password or key was found in the details. Never type a secret here: pick the login by name; its password stays in the vault.',
  SERVER_NOT_ALLOWED: "This server isn't allowed: cloud metadata, link-local, the platform's own servers, and loopback outside Development are always refused.",
  TLS_NOT_ALLOWED: 'This encryption setting is not allowed here. Use Mandatory or Strict encryption.',
  DISCOVERY_REQUIRED: 'This revision is waiting for Discover. Choose at least one table or view in Discover, then submit for approval again.',
  DISCOVERY_SELECTION_INVALID: 'The tables and views chosen no longer match the last discovery. Run Discover again and tick them again.',
  NO_DRAFT_REVISION: 'There is no draft revision to change. Details are frozen once a revision is submitted or approved.',
  JOB_OPEN: 'Wait for the running test or discovery to finish, then save again.',
  NOT_RELATIONAL: 'This connection is not a SQL Server connection.',
  DETAILS_FROZEN: 'These details are frozen because the revision was submitted or approved. They can no longer be changed.',
  DEFINITION_NOT_OWNED: 'This connection uses a shared definition, so it cannot be changed from the wizard.',
  // Mailbox connections (build-email-intake).
  SECURITY_INVALID: 'Choose implicit TLS or STARTTLS. Plain connections are not allowed.',
  MAILBOX_INVALID: 'The mailbox address is not valid.',
  PROTOCOL_INVALID: 'Choose IMAP. Microsoft 365 is not available yet.',
  PROTOCOL_NOT_AVAILABLE: 'Microsoft 365 is not available yet. Use IMAP.',
  PROTOCOL_MISMATCH: 'The protocol cannot be changed on an existing connection. Create a new connection to use another protocol.',
  DETAILS_REQUIRED: 'The mailbox details (server, port and security) are required.',
  CREDENTIAL_REQUIRED: 'Pick a mailbox login before submitting. Its user name and password stay in the vault.',
};

/** Wording of the sending (SMTP) problems of a mailbox connection (build-send-email-step), keyed by code, or by `path|code` where the same code means something else for IMAP. */
export const SEND_CODE_WORDS: Record<string, string> = {
  SEND_AS_INVALID: 'Send as must be one plain email address.',
  SEND_NOT_AVAILABLE: 'Sending email is not available for this connection type. Use an IMAP mailbox.',
  '$.mailbox.send.smtpServer|SERVER_INVALID': 'The SMTP server name is not valid. Use a host name or IP address with no path, port or credentials in it.',
  '$.mailbox.send.smtpPort|PORT_INVALID': 'Choose 587 with STARTTLS or 465 with TLS. Port 25 with no security is for Development only.',
  '$.mailbox.send.smtpSecurity|SECURITY_INVALID': 'Choose STARTTLS (587) or TLS (465). No security (port 25) is for Development only.',
};

/**
 * Words a failed connector or connection write.
 * @param error Whatever the client rejected with.
 * @param action A short verb phrase, for example `publish this version`.
 * @param maker The maker-checker sentence to use (publish or activate wording).
 * @returns The classified failure with the manifest problems, if any.
 * @remarks
 * Steps:
 * 1. A 403 with code MAKER_CHECKER is the maker-checker rule: show the plain message, not a generic "no permission".
 * 2. 413 is the 2 MiB import limit; 429 is the test rate limit; a 409 on a test request means one is already running.
 * 3. A 400 with an `errors` list keeps each path and message so the page can list them (as text).
 * 4. Anything else goes through the catalog's wording (stale version, forbidden, not found, network).
 */
export function describeFrameworkFailure(error: unknown, action: string, maker: string = MAKER_CHECKER_MESSAGE): FrameworkFailure {
  const none: readonly { path: string; message: string }[] = [];
  if (error instanceof ApiError) {
    if (error.code === 'MAKER_CHECKER') return { kind: 'maker-checker', message: maker, reload: false, problems: none };
    if (error.code === 'SUBMISSION_ALREADY_PENDING') return { kind: 'conflict', message: error.message, reload: false, problems: none };
    if (error.code === 'SCOPE_NAME_INVALID') return { ...describeCatalogFailure(error, action), problems: none };
    if (error.code === 'IMPORT_TOO_COMPLEX') return { kind: 'validation', message: 'That file is too complex to import: it is nested too deeply or has too many items or references. Nothing was imported. Split it or remove what is not needed.', reload: false, problems: none };
    if (error.code === 'USE_CONNECTION_WIZARD') return { kind: 'conflict', message: USE_CONNECTION_WIZARD_MESSAGE, reload: false, problems: none };
    if (error.code && error.status === 409 && RELATIONAL_CODE_WORDS[error.code]) return { kind: 'conflict', message: RELATIONAL_CODE_WORDS[error.code], reload: false, problems: none };
    if (error.status === 413) return { kind: 'validation', message: 'That file is larger than 2 MiB, so nothing was imported. Split it or remove what is not needed.', reload: false, problems: none };
    if (error.status === 429) return { kind: 'unknown', message: 'Too many requests just now. Wait a minute and try again.', reload: false, problems: none };
    if (error.status === 409 && /test/i.test(action)) return { kind: 'conflict', message: 'A test for this connection is already running. Wait for it to finish.', reload: false, problems: none };
    if (error.errors.length > 0 && error.errors.every((e) => e.code === 'DISCOVERY_REQUIRED')) return { kind: 'validation', message: RELATIONAL_CODE_WORDS.DISCOVERY_REQUIRED, reload: false, problems: none };
    if (error.errors.length > 0) {
      return {
        kind: 'validation',
        message: `The server did not accept this: ${error.errors.length} problem${error.errors.length === 1 ? '' : 's'} found. Nothing was saved.`,
        reload: false,
        problems: error.errors.map((e) => ({ path: e.path, message: SEND_CODE_WORDS[`${e.path}|${e.code}`] ?? SEND_CODE_WORDS[e.code] ?? RELATIONAL_CODE_WORDS[e.code] ?? e.message })),
      };
    }
  }
  return { ...describeCatalogFailure(error, action), problems: none };
}

/**
 * Shows a failure as an alert, with the manifest problems listed as plain text.
 * @param props The failure, and an optional reload action.
 * @returns A danger alert (or a warning for the maker-checker rule, which is expected, not a fault).
 */
export function FailureAlert({ failure, onReload }: { failure: FrameworkFailure; onReload?: () => void }) {
  return (
    <Alert tone={failure.kind === 'maker-checker' ? 'warning' : 'danger'} title={failure.kind === 'maker-checker' ? 'A second person is needed' : 'Not done'}>
      <span>{failure.message}</span>
      {failure.reload && onReload && (
        <button type="button" className="btn-secondary btn-sm ml-2" onClick={onReload}>
          Reload
        </button>
      )}
      {failure.problems.length > 0 && (
        <ul className="mt-1 list-disc pl-5">
          {failure.problems.map((p, i) => (
            <li key={`${p.path}-${i}`}>
              <span className="font-mono">{p.path || '(manifest)'}</span>
              {`: ${p.message}`}
            </li>
          ))}
        </ul>
      )}
    </Alert>
  );
}
