/**
 * File: Credentials.test.tsx
 * Added 2026-11-18 (build-connector-credentials). Covers the credential wording and rules the Console now carries:
 * the fixed-parameter collision rule (case-insensitive), the credential scope name rule, the test-connection message
 * variants for a credential failure and the SCOPE_NAME_INVALID wording. The databaseLogin option is tested in
 * DefinitionDetail.test.tsx.
 */
import { describe, expect, it } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { connectionTest } from '@/shared/test/connectorFrameworkFixtures';
import { describeCatalogFailure } from '../publishErrors';
import { scopeNameProblem } from './connectionForm';
import { describeTestOutcome } from './connectionTestMessages';
import { validateFixed } from './DefinitionToolSection';
import { readCredentialParameterNames } from './manifestForm';

describe('validateFixed credential collision', () => {
  const rows = [{ name: 'X-Api-Key', type: 'string' as const, value: 'abc' }];
  it('refuses a fixed parameter named like the credential carrier, ignoring case', () => {
    expect(validateFixed(rows, [], ['x-api-key'])).toHaveLength(1);
    expect(validateFixed([{ name: 'authorization', type: 'string', value: 'v' }], [], ['Authorization'])[0]).toMatch(/carries the connector's credential/);
  });
  it('accepts it when no credential carrier matches', () => {
    expect(validateFixed(rows, [], ['api_key'])).toEqual([]);
    expect(validateFixed(rows, [])).toEqual([]);
  });
});

describe('readCredentialParameterNames', () => {
  it('reads the apiKey placement name and Authorization for basic and bearer', () => {
    expect(readCredentialParameterNames(JSON.stringify({ auth: { type: 'apiKey', placement: { in: 'header', name: 'X-Key' } } }))).toEqual(['X-Key']);
    expect(readCredentialParameterNames(JSON.stringify({ auth: { type: 'basic' } }))).toEqual(['Authorization']);
    expect(readCredentialParameterNames(JSON.stringify({ auth: { type: 'bearer' } }))).toEqual(['Authorization']);
    expect(readCredentialParameterNames(JSON.stringify({ auth: { type: 'none' } }))).toEqual([]);
    expect(readCredentialParameterNames('not json')).toEqual([]);
  });
});

describe('scopeNameProblem', () => {
  it('accepts letters, digits and inner hyphens up to 40 characters, and empty', () => {
    for (const ok of ['', 'crm-prod', 'A1', 'a', 'a'.repeat(40)]) expect(scopeNameProblem(ok)).toBeNull();
  });
  it('refuses other names', () => {
    for (const bad of ['-a', 'a-', 'a b', 'a_b', 'a.b', 'a/b', 'a'.repeat(41), 'café']) expect(scopeNameProblem(bad)).not.toBeNull();
  });
});

describe('describeTestOutcome credential wording', () => {
  const t401 = connectionTest({ status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 401 });
  it('words a 401 or 403 on an Active revision as a rejected credential', () => {
    expect(describeTestOutcome(t401, 'Active').message).toContain('The server rejected the credential');
    expect(describeTestOutcome(connectionTest({ status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 403 }), 'Active').message).toContain('secret in the vault is current');
  });
  it('says a Draft is tested without the credential', () => {
    expect(describeTestOutcome(t401, 'Draft').message).toContain('tested without the credential');
  });
  it('gives the general sentence when the revision state is unknown', () => {
    const m = describeTestOutcome(t401).message;
    expect(m).toContain('The server rejected the credential');
    expect(m).toContain('Draft');
  });
  it('keeps the plain status wording for other statuses', () => {
    expect(describeTestOutcome(connectionTest({ status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 500 }), 'Active').message).toContain('answered with an error status');
  });
  it('mentions the credential and the audit on CONNECT_FAILED', () => {
    const m = describeTestOutcome(connectionTest({ status: 'Completed', resultCode: 'CONNECT_FAILED' })).message;
    expect(m).toContain('credential problem');
    expect(m).toContain('audit');
  });
});

describe('SCOPE_NAME_INVALID wording', () => {
  it('explains the rule and that nothing was saved', () => {
    const f = describeCatalogFailure(new ApiError('bad', 400, 'validation', 'SCOPE_NAME_INVALID'), 'save this connection');
    expect(f.kind).toBe('validation');
    expect(f.message).toContain('letters, digits and inner hyphens');
    expect(f.message).toContain('nothing was saved');
  });
});
