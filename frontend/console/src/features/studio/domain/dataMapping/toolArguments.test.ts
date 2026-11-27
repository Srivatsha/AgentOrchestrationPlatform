// File: toolArguments.test.ts
// Proves the tool.run Arguments helpers (build-run-tool-step): fields generated from an input schema (types, required, enum,
// unsupported), fixed parameters left out, and reading and rewriting single `name = value` lines without disturbing the others.

import { describe, expect, it } from 'vitest';
import { argumentTypeWords, fixedNamesOf, getArgumentValue, literalFitsField, operationColumnNames, setArgumentValue, toolArgumentFieldsOf } from './toolArguments';

const SCHEMA = JSON.stringify({
  type: 'object',
  required: ['status'],
  properties: {
    status: { type: 'string', enum: ['open', 'closed'], description: 'Order status' },
    page_size: { type: 'integer' },
    include_totals: { type: 'boolean' },
    customer: { type: 'string' },
    filter: { type: 'object' },
    Url: { type: 'string' },
  },
});

describe('toolArgumentFieldsOf', () => {
  it('maps string, number, boolean and enum properties and lists the rest as unsupported', () => {
    const r = toolArgumentFieldsOf(SCHEMA);
    expect(r.fields.map((f) => [f.name, f.kind, f.required])).toEqual([
      ['status', 'enum', true],
      ['page_size', 'number', false],
      ['include_totals', 'boolean', false],
      ['customer', 'string', false],
      ['Url', 'string', false],
    ]);
    expect(r.fields[0]).toMatchObject({ enumValues: ['open', 'closed'], description: 'Order status' });
    expect(r.unsupported).toEqual(['filter']);
    expect(r.declared).toEqual(['status', 'page_size', 'include_totals', 'customer', 'filter', 'Url']);
  });

  it('leaves out parameters the tool fixes', () => {
    const r = toolArgumentFieldsOf(SCHEMA, '{"status":"open","page_size":25}');
    expect(r.fields.map((f) => f.name)).toEqual(['include_totals', 'customer', 'Url']);
    expect(r.declared).not.toContain('status');
  });

  it('gives nothing for text that is not an object schema', () => {
    for (const text of ['not json', '[]', '{"type":"object"}', '']) expect(toolArgumentFieldsOf(text)).toEqual({ fields: [], unsupported: [], declared: [] });
  });
});

describe('fixedNamesOf', () => {
  it('reads member names and tolerates bad input', () => {
    expect(fixedNamesOf('{"a":1,"b":"x"}')).toEqual(['a', 'b']);
    expect(fixedNamesOf(null)).toEqual([]);
    expect(fixedNamesOf('[1]')).toEqual([]);
    expect(fixedNamesOf('nope')).toEqual([]);
  });
});

describe('getArgumentValue and setArgumentValue', () => {
  it('reads one line', () => {
    expect(getArgumentValue('a = 1\nb = {{input.x}}', 'b')).toBe('{{input.x}}');
    expect(getArgumentValue('a = 1', 'missing')).toBe('');
    expect(getArgumentValue(undefined, 'a')).toBe('');
  });

  it('adds a line to empty text, appends to existing text and replaces in place', () => {
    expect(setArgumentValue('', 'a', '1')).toBe('a = 1');
    expect(setArgumentValue(undefined, 'a', '1')).toBe('a = 1');
    expect(setArgumentValue('a = 1', 'b', '2')).toBe('a = 1\nb = 2');
    expect(setArgumentValue('a = 1\nb = 2', 'a', '9')).toBe('a = 9\nb = 2');
  });

  it('removes a line when the value is emptied, keeping comments and other lines', () => {
    expect(setArgumentValue('# note\na = 1\nb = 2', 'a', '')).toBe('# note\nb = 2');
    expect(setArgumentValue('a = 1', 'zzz', '')).toBe('a = 1');
  });

  it('keeps a value on one line', () => {
    expect(setArgumentValue('', 'a', 'x\ny')).toBe('a = x y');
  });
});

describe('type words, literal rules and output columns (build-project-connections-b)', () => {
  it('words each type', () => {
    const f = (schemaType: string, format: string | null = null) => argumentTypeWords({ schemaType, format });
    expect([f('integer'), f('number'), f('boolean'), f('string', 'date'), f('string', 'date-time'), f('string', 'uuid'), f('string')]).toEqual(['whole number', 'number', 'true or false', 'date', 'date and time', 'ID', 'text']);
  });

  it('applies the server text rules to a literal and never to a binding', () => {
    const int = { schemaType: 'integer', kind: 'number' as const };
    expect(['1042', '-7', '0'].every((v) => literalFitsField(int, v))).toBe(true);
    expect(['abc', ' 1042', '1,042', '1e3', '+5', '0x10', '1234567890123456789', '١٢'].some((v) => literalFitsField(int, v))).toBe(false);
    expect(literalFitsField(int, '{{item.x}}')).toBe(true);
    expect(literalFitsField(int, '')).toBe(true);
    const num = { schemaType: 'number', kind: 'number' as const };
    expect(literalFitsField(num, '12.5')).toBe(true);
    expect(literalFitsField(num, '12.')).toBe(false);
    expect(literalFitsField(num, '1'.repeat(30))).toBe(false);
    const bool = { schemaType: 'boolean', kind: 'boolean' as const };
    expect([literalFitsField(bool, 'TRUE'), literalFitsField(bool, 'false'), literalFitsField(bool, '1'), literalFitsField(bool, 'yes')]).toEqual([true, true, false, false]);
    expect(literalFitsField({ schemaType: 'string', kind: 'string' }, 'anything')).toBe(true);
  });

  it('reads the declared columns of one operation', () => {
    const m = JSON.stringify({ operations: [{ key: 'q', columns: [{ name: 'a' }, { name: 'b' }] }, { key: 'empty', columns: [] }] });
    expect(operationColumnNames(m, 'q')).toEqual(['a', 'b']);
    expect(operationColumnNames(m, 'empty')).toBeNull();
    expect(operationColumnNames(m, 'missing')).toBeNull();
    expect(operationColumnNames('nope', 'q')).toBeNull();
  });
});
