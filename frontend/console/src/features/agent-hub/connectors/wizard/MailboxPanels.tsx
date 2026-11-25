/**
 * File: MailboxPanels.tsx
 * Added 2026-11-20 (build-email-intake). The two mailbox panels, shared by the wizard's Test and Discover steps and the
 * connection's Test tab. `MailboxTestPanel` asks the Runner to sign in with the vault login and open the inbox (no message is
 * read) and words the result, including what the server supports (custom keywords, MOVE). `MailboxFoldersPanel` asks the Runner
 * to list the mailbox's folders (names only, at most 200) so the user can see what an intake can watch. Folder names come from
 * the mail server, so they are drawn as plain text only. When the platform did not hand the login over (HOST_NOT_LISTED) the
 * result sentence explains the binding rule (the login goes only to the server of an approved connection revision). Nothing here can hold a secret.
 * Updated 2026-11-25 (build-setup-getting-started): both panels take the wizard's optional `beforeRun` (early submit) and run it before the job in the same click; a refusal means no job.
 */
import { Alert, Button } from '@/shared/ui';
import { FailureAlert, type FrameworkFailure } from '../connectorDisplay';
import { describeMailboxCapabilities, describeMailboxOutcome, describeMailboxProgress, isMailboxJobOpen } from './mailboxMessages';
import { useBeforeRun } from './useBeforeRun';
import { useMailboxJob } from './useMailboxJob';

/**
 * The mailbox test panel.
 * @param props The connection id, the poll interval (tests shorten it), whether the user may request a test, the sentence about what the test does, and the login's scope name when known.
 * @returns The Run test button, the progress words, the worded result with the server's capabilities.
 * @remarks Steps: Run test posts a test job for the connection's Draft (else Active) revision and the hook polls it; while open say what is happening; at the end word the result code; on OK list what the server supports; on HOST_NOT_LISTED explain the binding rule.
 */
export function MailboxTestPanel({ connectionId, pollMs, canRun = true, intro, scopeName, beforeRun }: { connectionId: string; pollMs?: number; canRun?: boolean; intro?: string; scopeName?: string | null; beforeRun?: () => Promise<FrameworkFailure | null> }) {
  const { job, failure, running, start } = useMailboxJob(pollMs);
  const prep = useBeforeRun(beforeRun);
  const finished = job !== null && !isMailboxJobOpen(job);
  const outcome = finished ? describeMailboxOutcome(job, scopeName) : null;
  const capabilities = finished && job.resultCode === 'OK' ? describeMailboxCapabilities(job) : [];
  return (
    <div className="flex flex-col gap-3" data-testid="mailbox-test">
      {intro && <p className="text-sm text-ink-soft">{intro}</p>}
      {canRun ? (
        <div>
          <Button variant="primary" disabled={running || prep.preparing} onClick={() => void prep.run(() => start(connectionId, 'test'))}>
            {running || prep.preparing ? 'Testing...' : 'Run test'}
          </Button>
        </div>
      ) : (
        <p className="text-xs text-ink-muted">Testing needs permission to manage connectors.</p>
      )}
      {prep.prepFailure && <FailureAlert failure={prep.prepFailure} />}
      {failure && <FailureAlert failure={failure} />}
      {job && isMailboxJobOpen(job) && (
        <p role="status" className="text-sm text-ink-soft" data-testid="mailbox-progress">
          {describeMailboxProgress(job)}
        </p>
      )}
      {outcome && (
        <div data-testid="mailbox-outcome" data-tone={outcome.tone} data-code={job?.resultCode ?? undefined}>
          <Alert tone={outcome.tone === 'success' ? 'success' : outcome.tone === 'expired' ? 'warning' : 'danger'} title={outcome.title}>
            {outcome.message}
          </Alert>
        </div>
      )}
      {capabilities.length > 0 && (
        <ul className="list-disc pl-5 text-sm text-ink-soft" data-testid="mailbox-capabilities">
          {capabilities.map((c) => (
            <li key={c}>{c}</li>
          ))}
        </ul>
      )}
    </div>
  );
}

/**
 * The mailbox folders panel.
 * @param props The connection id, the poll interval, whether the user may request the list, and the login's scope name when known.
 * @returns The List folders button, the progress or failure, and the folder names as a plain list.
 * @remarks Steps: List folders posts a discover job and the hook polls it; a finished OK job shows its folder names as text (the names are the mail server's, never markup); other codes are worded.
 */
export function MailboxFoldersPanel({ connectionId, pollMs, canRun = true, scopeName, beforeRun }: { connectionId: string; pollMs?: number; canRun?: boolean; scopeName?: string | null; beforeRun?: () => Promise<FrameworkFailure | null> }) {
  const { job, failure, running, start } = useMailboxJob(pollMs);
  const prep = useBeforeRun(beforeRun);
  const finished = job !== null && !isMailboxJobOpen(job);
  const outcome = finished ? describeMailboxOutcome(job, scopeName) : null;
  const folders = finished && job.resultCode === 'OK' ? (job.folders ?? []) : [];
  return (
    <div className="flex flex-col gap-3" data-testid="folders-panel">
      <p className="text-sm text-ink-soft">The Runner lists the folders of this mailbox (names only, at most 200). You choose the folder to watch later, when you create an intake. Nothing in the mailbox is changed.</p>
      {canRun ? (
        <div>
          <Button variant="primary" disabled={running || prep.preparing} onClick={() => void prep.run(() => start(connectionId, 'discover'))}>
            {running || prep.preparing ? 'Listing...' : job ? 'List folders again' : 'List folders'}
          </Button>
        </div>
      ) : (
        <p className="text-xs text-ink-muted">Listing folders needs permission to manage connectors.</p>
      )}
      {prep.prepFailure && <FailureAlert failure={prep.prepFailure} />}
      {failure && <FailureAlert failure={failure} />}
      {job && isMailboxJobOpen(job) && (
        <p role="status" className="text-sm text-ink-soft" data-testid="folders-progress">
          {describeMailboxProgress(job)}
        </p>
      )}
      {outcome && (
        <div data-testid="folders-outcome" data-code={job?.resultCode ?? undefined}>
          <Alert tone={outcome.tone === 'success' ? 'success' : outcome.tone === 'expired' ? 'warning' : 'danger'} title={outcome.title}>
            {outcome.message}
          </Alert>
        </div>
      )}
      {folders.length > 0 && (
        <ul className="grid max-h-64 grid-cols-1 gap-x-6 gap-y-1 overflow-y-auto rounded-md border border-line bg-surface p-3 font-mono text-xs text-ink sm:grid-cols-2" data-testid="folders-list" aria-label="Mailbox folders">
          {folders.map((f) => (
            <li key={f} className="break-all">
              {f}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
