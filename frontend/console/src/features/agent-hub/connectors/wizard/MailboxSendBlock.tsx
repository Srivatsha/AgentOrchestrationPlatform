/**
 * File: MailboxSendBlock.tsx
 * Added 2026-11-29 (build-send-email-step). The "This connection can send email" block of a mailbox connection, shared by the
 * wizard's Details step and a saved connection's Details tab. A checkbox switches sending on; then the block asks for Send as (the
 * From address of every message), the SMTP server, and Port and security as one choice: 587 with STARTTLS, 465 with TLS, or 25
 * with no security (Development only: the server refuses it anywhere else). Nothing here holds a login: the sign-in comes from
 * each linked project's own login, never from a workflow, and sending is approved by a second person like the rest of the
 * connection. There is no daily limit and no Microsoft 365 option. On a saved, approved connection the block also has "Send a test
 * email to me" (a sendTest mailbox job; it only ever mails the signed-in user's own address). Values live in the wizard's `DetailsValues` under
 * `sendEnabled`, `sendAs`, `smtpServer`, `smtpPort` and `smtpSecurity`; `smtpChoiceFor` and the helpers below map them.
 */
import { useId } from 'react';
import { Alert, Button } from '@/shared/ui';
import { isMailboxJobOpen } from './mailboxMessages';
import { useMailboxJob } from './useMailboxJob';
import type { DetailsValues } from './wizardModel';

/** The three Port and security choices: the value is the port, the words say what each means. */
export const SMTP_CHOICES: ReadonlyArray<{ port: string; security: 'startTls' | 'implicitTls' | 'none'; label: string }> = [
  { port: '587', security: 'startTls', label: '587, STARTTLS (upgraded to TLS before sign-in)' },
  { port: '465', security: 'implicitTls', label: '465, TLS (encrypted from the first byte)' },
  { port: '25', security: 'none', label: '25, no security (Development only)' },
];

/** The security a port implies in the choices above. */
export function securityForPort(port: string): 'startTls' | 'implicitTls' | 'none' {
  return SMTP_CHOICES.find((c) => c.port === port)?.security ?? 'startTls';
}

/** The props of an adapter's extra Details section. */
export interface DetailsExtraProps {
  values: DetailsValues;
  problems: Record<string, string>;
  onValues(values: DetailsValues): void;
  /** Draws the controls read-only (a frozen revision or a missing permission). */
  disabled?: boolean;
  /** Set only on a saved connection's Details tab: where the "Send a test email to me" button works. Absent in the wizard (nothing is saved yet). */
  testEmail?: { connectionId: string; approved: boolean; saved: boolean; pollMs?: number };
}

/**
 * The "Send a test email to me" control: a button, a pending line and the server's own sentence.
 * @param props The connection, the poll interval, and whether the Sending settings on screen are the saved ones.
 * @returns The button with its status line.
 * @remarks Steps: the click posts a sendTest job (no recipient; the server mails the signed-in user's own address) and polls it; while Pending or Running the button is disabled and says so; a finished job shows its `message` as is (success or failure, never mapped from the code); Expired says no answer from the runner; a 409 refusal shows the server's sentence.
 */
function SendTestEmail({ connectionId, pollMs, saved }: { connectionId: string; pollMs?: number; saved: boolean }) {
  const { job, failure, running, start } = useMailboxJob(pollMs);
  const finished = job !== null && !isMailboxJobOpen(job);
  const ok = finished && job.status === 'Completed' && job.resultCode === 'OK';
  const text = finished ? (job.status === 'Expired' ? 'No answer from the runner. Try again.' : (job.message ?? 'The test email finished without a message. Try again.')) : null;
  return (
    <div className="flex flex-col gap-2" data-testid="send-test-email">
      <div>
        <Button variant="secondary" disabled={running || !saved} onClick={() => void start(connectionId, 'sendTest')}>
          {running ? 'Sending a test email...' : 'Send a test email to me'}
        </Button>
      </div>
      <p className="text-xs text-ink-muted">Sends one message to your own address only, from the Send as address.{!saved && ' Save the details first.'}</p>
      {running && (
        <p role="status" className="text-xs text-ink-muted">
          Waiting for a runner to send it...
        </p>
      )}
      {text && <Alert tone={ok ? 'success' : 'danger'}>{text}</Alert>}
      {failure && <Alert tone="danger">{failure.message}</Alert>}
    </div>
  );
}

/**
 * The "This connection can send email" block.
 * @param props The values, the problems to show, the change callback, whether the controls are read-only, and (saved connections only) the test-email settings.
 * @returns A fieldset with the checkbox and, when it is ticked, Send as, SMTP server, Port and security and, on a saved approved connection, the test-email button.
 * @remarks Steps: the checkbox stores "true" or "" in `sendEnabled`; the port choice sets the port and its security together; every field shows its own problem under it; on a saved connection the button shows once approved, otherwise a hint says to approve first.
 */
export function MailboxSendBlock({ values, problems, onValues, disabled = false, testEmail }: DetailsExtraProps) {
  const id = useId();
  const enabled = values.sendEnabled === 'true';
  const port = values.smtpPort || '587';
  /** Sets one value. */
  const set = (key: string, value: string) => onValues({ ...values, [key]: value });
  return (
    <fieldset className="flex flex-col gap-3 rounded-md border border-line p-3" data-testid="mailbox-send-block">
      <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">Sending</legend>
      <label className="flex items-center gap-2 text-sm text-ink" htmlFor={`${id}-on`}>
        <input
          id={`${id}-on`}
          type="checkbox"
          checked={enabled}
          disabled={disabled}
          onChange={(e) => onValues(e.target.checked ? { ...values, sendEnabled: 'true', smtpPort: values.smtpPort || '587', smtpSecurity: values.smtpSecurity || 'startTls' } : { ...values, sendEnabled: '' })}
        />
        This connection can send email
      </label>
      {!enabled && <p className="text-xs text-ink-muted">Off: workflows cannot send email through this connection. Turning it on is approved by a second person, like the rest of the connection.</p>}
      {enabled && (
        <>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div>
              <label className="field-label" htmlFor={`${id}-as`}>
                Send as
              </label>
              <input id={`${id}-as`} className="field-input" type="text" value={values.sendAs ?? ''} disabled={disabled} aria-invalid={problems.sendAs ? true : undefined} aria-describedby={problems.sendAs ? `${id}-as-err` : undefined} onChange={(e) => set('sendAs', e.target.value)} />
              <p className="mt-1 text-xs text-ink-muted">The From address of every message sent through this connection.</p>
              {problems.sendAs && (
                <p id={`${id}-as-err`} role="alert" className="mt-1 text-xs text-danger">
                  {problems.sendAs}
                </p>
              )}
            </div>
            <div>
              <label className="field-label" htmlFor={`${id}-server`}>
                SMTP server
              </label>
              <input id={`${id}-server`} className="field-input" type="text" value={values.smtpServer ?? ''} disabled={disabled} aria-invalid={problems.smtpServer ? true : undefined} aria-describedby={problems.smtpServer ? `${id}-server-err` : undefined} onChange={(e) => set('smtpServer', e.target.value)} />
              {problems.smtpServer && (
                <p id={`${id}-server-err`} role="alert" className="mt-1 text-xs text-danger">
                  {problems.smtpServer}
                </p>
              )}
            </div>
            <div className="sm:col-span-2">
              <label className="field-label" htmlFor={`${id}-port`}>
                Port and security
              </label>
              <select
                id={`${id}-port`}
                className="field-input"
                value={port}
                disabled={disabled}
                aria-describedby={problems.smtpPort || problems.smtpSecurity ? `${id}-port-err` : undefined}
                onChange={(e) => onValues({ ...values, smtpPort: e.target.value, smtpSecurity: securityForPort(e.target.value) })}
              >
                {SMTP_CHOICES.map((c) => (
                  <option key={c.port} value={c.port}>
                    {c.label}
                  </option>
                ))}
              </select>
              {(problems.smtpPort || problems.smtpSecurity) && (
                <p id={`${id}-port-err`} role="alert" className="mt-1 text-xs text-danger">
                  {problems.smtpPort ?? problems.smtpSecurity}
                </p>
              )}
            </div>
          </div>
          <p className="text-xs text-ink-muted">The sign-in comes from each linked project&apos;s own login, never from the workflow. A project may send only when its link has Send email ticked.</p>
          {testEmail &&
            (testEmail.approved ? <SendTestEmail connectionId={testEmail.connectionId} pollMs={testEmail.pollMs} saved={testEmail.saved} /> : <p className="text-xs text-ink-muted">Send a test email after the connection is approved.</p>)}
        </>
      )}
    </fieldset>
  );
}

/**
 * Checks the send values.
 * @param values The Details values.
 * @returns Problems keyed `smtpServer`, `smtpPort` and `sendAs`; nothing when sending is off.
 * @remarks Steps: skip when sending is off; the server must be a host name or address only (no spaces, slashes, @ or credentials); the port must be one of the three choices; Send as must be one plain address.
 */
export function sendProblems(values: DetailsValues): Record<string, string> {
  const problems: Record<string, string> = {};
  if (values.sendEnabled !== 'true') return problems;
  const server = (values.smtpServer ?? '').trim();
  if (server === '') problems.smtpServer = 'The SMTP server is required.';
  else if (server.length > 253 || /[\s/\\@?#]/.test(server) || [...server].some((c) => c.charCodeAt(0) < 32)) problems.smtpServer = 'Use a host name or IP address only: no spaces, slashes, @ or credentials in it.';
  const port = values.smtpPort || '587';
  if (!SMTP_CHOICES.some((c) => c.port === port)) problems.smtpPort = 'Choose 587 with STARTTLS or 465 with TLS (25 is for Development only).';
  const sendAs = (values.sendAs ?? '').trim();
  if (sendAs === '') problems.sendAs = 'Send as is required.';
  else if (!/^[^\s@<>;,]+@[^\s@<>;,]+\.[^\s@<>;,]+$/.test(sendAs) || sendAs.length > 254) problems.sendAs = 'Enter one email address, for example ap-team@example.com.';
  return problems;
}
