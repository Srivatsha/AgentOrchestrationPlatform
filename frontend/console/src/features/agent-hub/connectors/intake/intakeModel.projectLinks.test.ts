/**
 * File: intakeModel.projectLinks.test.ts
 * Added 2026-11-26 (build-project-connections A8). The intake wording for a project that has no approved link to its mailbox connection: one plain
 * sentence for the 409 PROJECT_NOT_LINKED on create or start, for the paused reason, and for a message reason.
 */
import { describe, expect, it } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PROJECT_NOT_LINKED_MESSAGE, describeIntakeFailure, describePausedReason, describeReason } from './intakeModel';

const SENTENCE = "This project is not linked to this mailbox connection (or its login was replaced). A project admin can link it on the connection's Projects tab.";

describe('PROJECT_NOT_LINKED wording', () => {
  it('is the one agreed sentence', () => {
    expect(PROJECT_NOT_LINKED_MESSAGE).toBe(SENTENCE);
  });

  it('words a paused intake and a message reason', () => {
    expect(describePausedReason('PROJECT_NOT_LINKED')).toBe(SENTENCE);
    expect(describeReason('PROJECT_NOT_LINKED')).toBe(SENTENCE);
  });

  it('words the 409 of create or start (the code travels in the problem detail)', () => {
    const e = new ApiError('Conflict.', 409, 'unknown', 'PROJECT_NOT_LINKED');
    e.detail = 'PROJECT_NOT_LINKED';
    expect(describeIntakeFailure(e, 'start this intake')).toEqual([SENTENCE]);
  });
});
