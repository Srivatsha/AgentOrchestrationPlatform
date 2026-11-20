/**
 * File: intakeModel.test.ts
 * Added 2026-11-20 (build-email-intake). Pure tests of the intake form rules and wording: the server's own limits (poll 60 to
 * 86,400, 1 to 50 per check, folder and move folder rules, from filter shape), the write body (only the chosen target's id, a move
 * folder only with Move), the plain words for paused reasons, message reason codes and the last cycle, and the wording of the
 * server's 400, 403 and 409 codes. The filter note says filters are not security.
 */
import { describe, expect, it } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { folderJob, intake, mailboxJob } from '@/shared/test/intakeFixtures';
import { describeMailboxOutcome } from '../wizard/mailboxMessages';
import { FILTER_NOTE, describeAttachments, describeIntakeFailure, describeLastCycle, describePausedReason, describeReason, emptyIntakeForm, formFromIntake, toIntakeInput, validateIntakeForm } from './intakeModel';

/** A valid form for a queue target. */
function valid() {
  return { ...emptyIntakeForm(), name: 'Invoices', targetQueueId: 'q1' };
}

describe('validateIntakeForm', () => {
  it('accepts the defaults with a name and a target', () => {
    expect(validateIntakeForm(valid())).toEqual({});
  });

  it('holds the poll interval to 60..86400 and messages per check to 1..50', () => {
    expect(validateIntakeForm({ ...valid(), pollIntervalSeconds: '59' }).pollIntervalSeconds).toMatch(/60 to 86,400/);
    expect(validateIntakeForm({ ...valid(), pollIntervalSeconds: '86401' }).pollIntervalSeconds).toBeDefined();
    expect(validateIntakeForm({ ...valid(), pollIntervalSeconds: '60' }).pollIntervalSeconds).toBeUndefined();
    expect(validateIntakeForm({ ...valid(), pollIntervalSeconds: '86400' }).pollIntervalSeconds).toBeUndefined();
    expect(validateIntakeForm({ ...valid(), pollIntervalSeconds: '1.5' }).pollIntervalSeconds).toBeDefined();
    expect(validateIntakeForm({ ...valid(), maxMessagesPerCycle: '0' }).maxMessagesPerCycle).toBeDefined();
    expect(validateIntakeForm({ ...valid(), maxMessagesPerCycle: '51' }).maxMessagesPerCycle).toBeDefined();
    expect(validateIntakeForm({ ...valid(), maxMessagesPerCycle: '50' }).maxMessagesPerCycle).toBeUndefined();
  });

  it('checks folders: no wildcard, no outer space; Move needs a different folder', () => {
    expect(validateIntakeForm({ ...valid(), folder: 'IN*' }).folder).toBeDefined();
    expect(validateIntakeForm({ ...valid(), folder: ' INBOX' }).folder).toBeDefined();
    expect(validateIntakeForm({ ...valid(), folder: '' }).folder).toBeDefined();
    expect(validateIntakeForm({ ...valid(), processedAction: 'Move', moveFolder: '' }).moveFolder).toBeDefined();
    expect(validateIntakeForm({ ...valid(), processedAction: 'Move', moveFolder: 'INBOX' }).moveFolder).toBeDefined();
    expect(validateIntakeForm({ ...valid(), processedAction: 'Move', moveFolder: 'Done' }).moveFolder).toBeUndefined();
  });

  it('checks the from filter as an address or @domain', () => {
    expect(validateIntakeForm({ ...valid(), fromFilter: '@supplier.example' }).fromFilter).toBeUndefined();
    expect(validateIntakeForm({ ...valid(), fromFilter: 'ap@supplier.example' }).fromFilter).toBeUndefined();
    expect(validateIntakeForm({ ...valid(), fromFilter: 'supplier.example' }).fromFilter).toBeDefined();
    expect(validateIntakeForm({ ...valid(), fromFilter: 'a b@x.example' }).fromFilter).toBeDefined();
  });

  it('needs a name, a kind and the chosen target', () => {
    expect(validateIntakeForm({ ...valid(), name: ' ' }).name).toBeDefined();
    expect(validateIntakeForm({ ...valid(), allowedKinds: [] }).allowedKinds).toBeDefined();
    expect(validateIntakeForm({ ...valid(), targetQueueId: '' }).targetQueueId).toBeDefined();
    expect(validateIntakeForm({ ...valid(), targetKind: 'Workflow', targetQueueId: 'q1' }).targetWorkflowId).toBeDefined();
  });
});

describe('toIntakeInput', () => {
  it('sends only the chosen target and a move folder only with Move', () => {
    const body = toIntakeInput({ ...valid(), moveFolder: 'ignored', fromFilter: ' ', targetWorkflowId: 'w-stale' }, 'conn-1');
    expect(body).toMatchObject({ connectionId: 'conn-1', processedAction: 'Keyword', moveFolder: null, fromFilter: null, targetKind: 'Queue', targetQueueId: 'q1', targetWorkflowId: null, pollIntervalSeconds: 120, maxMessagesPerCycle: 50 });
    const move = toIntakeInput({ ...valid(), processedAction: 'Move', moveFolder: 'Done', targetKind: 'Workflow', targetWorkflowId: 'w1' }, 'conn-1');
    expect(move).toMatchObject({ moveFolder: 'Done', targetKind: 'Workflow', targetQueueId: null, targetWorkflowId: 'w1' });
  });

  it('round-trips a stored intake through the form', () => {
    const i = intake({ processedAction: 'Move', moveFolder: 'Done', targetKind: 'Workflow', targetId: 'w1', fromFilter: null });
    const body = toIntakeInput(formFromIntake(i), i.connectionId);
    expect(body).toMatchObject({ name: i.name, folder: 'INBOX', moveFolder: 'Done', targetWorkflowId: 'w1', targetQueueId: null, hasAttachment: true, allowedKinds: ['pdf', 'png'] });
  });
});

describe('wording', () => {
  it('says filters are a convenience and not security', () => {
    expect(FILTER_NOTE).toMatch(/not security/i);
    expect(FILTER_NOTE).toMatch(/convenience/i);
  });

  it('words paused reasons, message reasons and the last cycle', () => {
    expect(describePausedReason('NO_PROMOTED_VERSION')).toMatch(/promoted version/);
    expect(describePausedReason('SOMETHING_NEW')).toMatch(/paused/);
    expect(describeReason('MESSAGE_TOO_LARGE')).toMatch(/larger than the size limit/);
    expect(describeReason(null)).toBe('—');
    expect(describeLastCycle(intake())).toBe('Finished: 4 listed, 3 stored, 1 refused, 0 skipped.');
    expect(describeLastCycle(intake({ lastCycle: null }))).toBe('No check has run yet.');
    expect(describeLastCycle(intake({ lastCycle: { startedAt: 'x', completedAt: null, resultCode: null, listed: 0, stored: 0, refused: 0, skipped: 0 } }))).toBe('A check is running now.');
    expect(describeAttachments({ attachmentsAccepted: 2, attachmentsRefused: 1 } as never)).toBe('2 accepted, 1 refused');
  });

  it('words every intake pause reason, cycle result and message reason the server can send, including the cycle-1 additions', () => {
    for (const code of ['ARTIFACT_QUOTA', 'KEYWORDS_NOT_SUPPORTED', 'HOST_MISMATCH', 'HOST_NOT_LISTED', 'TARGET_GONE', 'CYCLE_FAILED']) {
      expect(describePausedReason(code)).not.toMatch(/^The platform paused this intake\. Open/);
    }
    expect(describePausedReason('HOST_MISMATCH')).toMatch(/not the one the login was approved for/);
    expect(describeReason('RUN_QUOTA')).toMatch(/run limit/);
    expect(describeReason('DISPATCH_RETRY')).toMatch(/tried again/);
    expect(describeReason('TENANT_LIMIT')).toMatch(/rate limit/);
    expect(describeReason('ARTIFACT_QUOTA')).toMatch(/storage limit/);
    for (const code of ['HOST_MISMATCH', 'KEYWORDS_NOT_SUPPORTED', 'ARTIFACT_QUOTA', 'LEASE_LOST', 'CYCLE_FAILED', 'RATE_LIMITED']) {
      const cycle = intake({ lastCycle: { startedAt: 'x', completedAt: 'y', resultCode: code, listed: 0, stored: 0, refused: 0, skipped: 0 } });
      expect(describeLastCycle(cycle)).not.toMatch(/does not recognise/);
    }
  });

  it('words HOST_MISMATCH for a mailbox Test and a folder list, with no allowed-hosts hint', () => {
    const test = describeMailboxOutcome(mailboxJob({ resultCode: 'HOST_MISMATCH' }));
    expect(test.tone).toBe('failure');
    expect(test.message).toMatch(/nothing connected/);
    expect(test.message).not.toMatch(/does not recognise/);
    expect(test.suggestAllowedHosts).toBe(false);
    expect(describeMailboxOutcome(folderJob({ resultCode: 'HOST_MISMATCH' })).message).toBe(test.message);
  });

  it('words the server codes of a 400, a 409 and a 403, never a typed value', () => {
    const bad = new ApiError('x', 400, 'validation');
    bad.errors = [{ code: 'POLL_INTERVAL_INVALID', path: 'pollIntervalSeconds', message: 'POLL_INTERVAL_INVALID' }, { code: 'TARGET_NOT_IN_PROJECT', path: 'targetId', message: 'TARGET_NOT_IN_PROJECT' }];
    expect(describeIntakeFailure(bad, 'save')).toEqual(['The poll interval must be from 60 to 86,400 seconds.', 'The queue or workflow is not in this project.']);
    const conflict = new ApiError('Conflict.', 409, 'already-resolved');
    conflict.detail = 'INTAKE_RUNNING';
    expect(describeIntakeFailure(conflict, 'edit')[0]).toMatch(/Stop the intake/);
    const forbidden = new ApiError('Forbidden.', 403, 'forbidden');
    forbidden.detail = 'TARGET_PERMISSION_MISSING';
    expect(describeIntakeFailure(forbidden, 'start')[0]).toMatch(/permission to manage queues/);
    expect(describeIntakeFailure(new ApiError('x', 403, 'forbidden'), 'stop it')[0]).toBe('You do not have permission to stop it.');
    expect(describeIntakeFailure(new ApiError('x', 404, 'not-found'), 'x')[0]).toMatch(/not available/);
  });
});
