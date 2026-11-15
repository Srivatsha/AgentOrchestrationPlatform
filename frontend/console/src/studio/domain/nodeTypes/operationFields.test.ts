/**
 * File: operationFields.test.ts
 * Tests for operationFieldsOf: simple properties become fields, and a schema property named like a reserved node property
 * (the node's own Url, ConnectorType, retry keys and so on) is unrenderable so it can never overwrite that node property.
 */
import { describe, expect, it } from 'vitest';
import { operationFieldsOf } from './operationFields';

describe('operationFieldsOf reserved names', () => {
  it('refuses every reserved node property name and still renders the others', () => {
    const reserved = ['ConnectorType', 'ConnectorOperationKey', 'ScopeName', 'Url', 'Method', 'Body', 'MaxAttempts', 'BackoffSeconds', 'TimeoutSeconds'];
    const properties = Object.fromEntries([...reserved, 'selector'].map((n) => [n, { type: 'string' }]));

    const { fields, unsupported } = operationFieldsOf(JSON.stringify({ type: 'object', properties }));

    expect(fields.map((f) => f.name)).toEqual(['selector']);
    expect([...unsupported].sort()).toEqual([...reserved].sort());
  });

  it('matches names exactly, so a lower-case url is an ordinary field', () => {
    const { fields, unsupported } = operationFieldsOf(JSON.stringify({ type: 'object', properties: { url: { type: 'string' } } }));

    expect(fields.map((f) => f.name)).toEqual(['url']);
    expect(unsupported).toEqual([]);
  });
});
