// File: inputBindings.test.ts
// Tests for reading and editing the agent InputBindings text one field at a time (build-agent-contracts): parsing,
// how a stored value is shown, how typed text becomes a value, and setInputField (set, clear, optional wrapper, key order,
// undeclared keys kept, invalid text left alone). Also the Map Data mapping reader.

import { describe, expect, it } from 'vitest';
import { displayOf, readInputBindings, setInputField, valueFromText } from './inputBindings';
import { leafText, mappingOutputKeys, parseMapping, MAX_MAPPING_VALUES } from './transformMapping';

describe('readInputBindings', () => {
  it('reads blank text as empty and an object as itself', () => {
    expect(readInputBindings('')).toEqual({ ok: true, value: {} });
    expect(readInputBindings('{"a":"b"}')).toEqual({ ok: true, value: { a: 'b' } });
  });

  it('refuses text that is not a JSON object', () => {
    expect(readInputBindings('[1]')).toMatchObject({ ok: false });
    expect(readInputBindings('{bad')).toMatchObject({ ok: false });
  });
});

describe('displayOf and valueFromText', () => {
  it('shows strings as they are, other literals as JSON, and sees through $optional', () => {
    expect(displayOf(undefined)).toEqual({ text: '', optional: false });
    expect(displayOf('{{nodes.x.output.result.a}}')).toEqual({ text: '{{nodes.x.output.result.a}}', optional: false });
    expect(displayOf(5)).toEqual({ text: '5', optional: false });
    expect(displayOf({ $optional: '{{input.x}}' })).toEqual({ text: '{{input.x}}', optional: true });
  });

  it('types a number, boolean, object or list when the field is typed so, and keeps a binding as text', () => {
    expect(valueFromText('42', 'integer')).toBe(42);
    expect(valueFromText('4.5', 'number')).toBe(4.5);
    expect(valueFromText('true', 'boolean')).toBe(true);
    expect(valueFromText('{"a":1}', 'object')).toEqual({ a: 1 });
    expect(valueFromText('[1,2]', 'array')).toEqual([1, 2]);
    expect(valueFromText('{{nodes.x.output.result.n}}', 'number')).toBe('{{nodes.x.output.result.n}}');
    expect(valueFromText('{{nodes.x.output.result.o}}', 'object')).toBe('{{nodes.x.output.result.o}}');
    expect(valueFromText('42', 'string')).toBe('42');
    expect(valueFromText('abc', 'number')).toBe('abc');
  });
});

describe('setInputField prototype safety', () => {
  it('refuses __proto__, constructor and prototype and never pollutes Object.prototype', () => {
    for (const name of ['__proto__', 'constructor', 'prototype']) {
      expect(setInputField('{"a":1}', ['a'], name, '{"polluted":true}', 'object', false)).toBe('{"a":1}');
    }
    expect(({} as Record<string, unknown>)['polluted']).toBeUndefined();
  });

  it('keeps a stored __proto__ key as plain data and does not treat inherited names as present', () => {
    const text = setInputField('{"__proto__":{"x":1},"b":2}', ['toString', 'b'], 'c', '3', 'number', false);
    expect(JSON.parse(text)).toEqual(JSON.parse('{"b":2,"__proto__":{"x":1},"c":3}'));
    expect(Object.keys(JSON.parse(text) as object)).not.toContain('toString');
    expect(({} as Record<string, unknown>)['x']).toBeUndefined();
  });
});

describe('setInputField', () => {
  const order = ['vendor', 'total', 'currency'];

  it('sets a field, keeps the schema order and preserves keys the schema does not declare', () => {
    let text = setInputField('', order, 'total', '{{nodes.e.output.result.total}}', 'number', false);
    text = setInputField(text, order, 'vendor', 'ACME', 'string', false);
    expect(JSON.parse(text)).toEqual({ vendor: 'ACME', total: '{{nodes.e.output.result.total}}' });
    expect(Object.keys(JSON.parse(text))).toEqual(['vendor', 'total']);
    const withExtra = setInputField('{"zzz":1,"vendor":"x"}', order, 'currency', 'USD', 'string', false);
    expect(Object.keys(JSON.parse(withExtra))).toEqual(['vendor', 'currency', 'zzz']);
  });

  it('wraps a text value as $optional when asked, and clears a field and an empty object', () => {
    const optional = setInputField('', order, 'currency', '{{input.currency}}', 'string', true);
    expect(JSON.parse(optional)).toEqual({ currency: { $optional: '{{input.currency}}' } });
    const cleared = setInputField(optional, order, 'currency', '', 'string', false);
    expect(cleared).toBe('');
  });

  it('leaves text that is not a JSON object alone', () => {
    expect(setInputField('{bad', order, 'vendor', 'x', 'string', false)).toBe('{bad');
  });
});

describe('parseMapping', () => {
  it('accepts an object, reports bad JSON, a non-object and a value count over the limit', () => {
    expect(parseMapping('{"a":{"b":"{{input.x}}"}}')).toMatchObject({ ok: true });
    expect(parseMapping('{oops')).toMatchObject({ ok: false });
    expect(parseMapping('[1]')).toMatchObject({ ok: false });
    const many = JSON.stringify(Object.fromEntries(Array.from({ length: MAX_MAPPING_VALUES + 5 }, (_, i) => [`k${i}`, i])));
    expect(parseMapping(many)).toMatchObject({ ok: false });
  });

  it('refuses nesting deeper than 8 levels', () => {
    let deep: unknown = 1;
    for (let i = 0; i < 9; i++) deep = { n: deep };
    expect(parseMapping(JSON.stringify(deep))).toMatchObject({ ok: false });
  });
});

describe('mappingOutputKeys and leafText', () => {
  it('names the top-level keys with the type of each value', () => {
    expect(mappingOutputKeys('{"subject":{"a":1},"rules":["x"],"n":2,"t":"{{input.x}}","ok":true}')).toEqual([
      { key: 'subject', type: 'object' },
      { key: 'rules', type: 'array' },
      { key: 'n', type: 'number' },
      { key: 't', type: 'string' },
      { key: 'ok', type: 'boolean' },
    ]);
    expect(mappingOutputKeys('{bad')).toEqual([]);
    expect(mappingOutputKeys(undefined)).toEqual([]);
  });

  it('reads strings and $optional wrappers and nothing else', () => {
    expect(leafText('x')).toEqual({ text: 'x', optional: false });
    expect(leafText({ $optional: 'y' })).toEqual({ text: 'y', optional: true });
    expect(leafText({ $optional: 'y', other: 1 })).toBeNull();
    expect(leafText(3)).toBeNull();
  });
});
