/**
 * File: testRunInput.test.ts
 * Tests for the Test run input helpers: JSON validation and per-workflow session memory.
 */
import { beforeEach, describe, expect, it } from 'vitest';
import { checkRunInput, getLastRunInput, setLastRunInput } from './testRunInput';

describe('checkRunInput', () => {
  it('treats blank text as an empty object', () => {
    expect(checkRunInput('  ')).toEqual({ ok: true, json: '{}' });
  });

  it('accepts valid JSON as typed (trimmed, not re-serialized)', () => {
    expect(checkRunInput(' { "a" : 1 } ')).toEqual({ ok: true, json: '{ "a" : 1 }' });
  });

  it('rejects invalid JSON with a message', () => {
    const result = checkRunInput('{oops');
    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.message).toMatch(/^Not valid JSON/);
  });
});

describe('last run input memory', () => {
  beforeEach(() => window.sessionStorage.clear());

  it('defaults to {} and remembers per workflow', () => {
    expect(getLastRunInput('wf-1')).toBe('{}');
    setLastRunInput('wf-1', '{"x":1}');
    expect(getLastRunInput('wf-1')).toBe('{"x":1}');
    expect(getLastRunInput('wf-2')).toBe('{}');
  });
});
