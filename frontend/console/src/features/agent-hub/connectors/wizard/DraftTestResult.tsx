/**
 * File: DraftTestResult.tsx
 * Added 2026-11-19 (build-connection-wizard). The plain-language result of a test of a Draft revision, shared by the
 * wizard's Test step and the connection's Test tab. It shows, in order: progress words while the Runner works, the
 * outcome of the call (one sentence per result code, with the HTTP status and time), the sentence about the credential
 * (the EXACT design text "This host is not allowed for credential <scope>; ask an Admin to allow it." when the host is
 * not on the scope's list, so the user knows the call ran without it), and a short redacted preview of the answer. The
 * preview is a type skeleton the Runner built (keys and type names, never a value); it is shown as plain text.
 * Updated 2026-11-19 (revision 1): an Active revision's test or sample request on a scope with no allowed hosts runs WITHOUT the
 * credential and reports NoAllowedHosts, so the same "not allowed" sentence with its "No allowed hosts are set..." tail is shown
 * for Active and Draft alike, and a 401 or 403 is worded as expected because the credential was not sent.
 */
import type { ConnectionTest } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, JsonView } from '@/shared/ui';
import { describeTestOutcome, describeTestProgress, isTerminal } from '../connectionTestMessages';
import { credentialSentence } from './wizardModel';

/**
 * The test result.
 * @param props The test (or null before one ran), the credential scope name of the tested revision (for the sentence about the credential) and, optionally, the tested revision's status (used only when the server does not say whether the credential was sent).
 * @returns Nothing before a test; progress words while open; else the outcome, the credential sentence and the preview.
 * @remarks
 * Steps:
 * 1. While Pending or Running say what is happening.
 * 2. At the end word the result code. A rejected call (401 or 403) is worded as a credential rejection when the credential was sent, and as an expected rejection when it was not.
 * 3. Add the credential sentence when there is one (not sent because the host is not allowed, sent, or could not be delivered).
 * 4. Add the redacted preview when the Runner built one.
 */
export function DraftTestResult({ test, scope, revisionStatus }: { test: ConnectionTest | null; scope: string | null | undefined; revisionStatus?: string }) {
  if (!test) return null;
  if (!isTerminal(test)) {
    return (
      <p role="status" className="text-sm text-ink-soft" data-testid="test-progress">
        {describeTestProgress(test)}
      </p>
    );
  }
  // When the Runner says whether it sent the credential, that decides the wording of a 401 or 403; older servers do not say, so the revision's status is used.
  const notSent = test.credentialMode === 'HostNotAllowed' || test.credentialMode === 'NoAllowedHosts' || test.credentialMode === 'CredentialFailed';
  const outcome = describeTestOutcome(test, test.credentialMode === 'Used' ? 'Active' : notSent ? 'NotSent' : test.credentialMode ? 'Draft' : revisionStatus ?? 'Draft');
  const sentence = credentialSentence(test, scope);
  return (
    <div className="flex flex-col gap-2" data-testid="draft-test-result">
      <div data-testid="test-outcome" data-tone={outcome.tone}>
        <Alert tone={outcome.tone === 'success' ? 'success' : outcome.tone === 'expired' ? 'warning' : 'danger'} title={outcome.title}>
          {outcome.message}
        </Alert>
      </div>
      {sentence && (
        <div data-testid="credential-message" data-credential-mode={test.credentialMode ?? undefined}>
          <Alert tone={notSent ? 'warning' : 'info'} title={notSent ? 'The credential was not sent' : 'Credential'}>
            {sentence}
          </Alert>
        </div>
      )}
      {test.previewJson && (
        <div>
          <p className="text-xs text-ink-muted">A short preview of the answer. Only the shape is shown, never the values.</p>
          <JsonView value={test.previewJson} label="Redacted preview of the answer" testId="test-preview" maxHeightClass="max-h-48" />
        </div>
      )}
    </div>
  );
}
