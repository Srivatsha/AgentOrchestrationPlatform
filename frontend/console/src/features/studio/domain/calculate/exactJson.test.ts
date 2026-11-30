// File: exactJson.test.ts
// Tests for the exact JSON reader and the helpers built on it (build-calculate-step): numbers keep their source text (no float round trip), the conversion to engine
// bindings follows the server's JsonValues (string stays text, null is missing, array of objects is a list), sample values typed by a person become values (never expressions),
// and a Calculate step's output reads into name and value rows with yes/no and ISO text. Also the editor's colouring: it keeps every character and marks the error run.

import { describe, expect, it } from 'vitest';
import { evaluateExpressions } from './engine';
import { parseExactJson, parseSampleValue, readCalculateOutput, toBindingValue } from './exactJson';
import { lineSegments } from './highlight';
import type { BindingValue } from './values';

describe('parseExactJson', () => {
  it('keeps numbers as their source text', () => {
    const json = parseExactJson('{"a": 12.10, "b": 12345678901234567890.123456789, "c": 1e3}');
    expect(json).toEqual({ kind: 'object', entries: [['a', { kind: 'number', raw: '12.10' }], ['b', { kind: 'number', raw: '12345678901234567890.123456789' }], ['c', { kind: 'number', raw: '1e3' }]] });
  });

  it('reads strings with escapes, booleans, null, arrays and nesting', () => {
    expect(parseExactJson('["a\\n\\u0041\\"", true, false, null, [], {}]')).toEqual({
      kind: 'array',
      items: [{ kind: 'string', value: 'a\nA"' }, { kind: 'bool', value: true }, { kind: 'bool', value: false }, { kind: 'null' }, { kind: 'array', items: [] }, { kind: 'object', entries: [] }],
    });
  });

  it('refuses malformed text and very deep nesting instead of throwing', () => {
    for (const bad of ['', '{', '[1,]', '{"a" 1}', '{"a":1,}', '"abc', 'tru', '1 2', '{"a":"\\x"}', '[1 2]']) expect(parseExactJson(bad)).toBeNull();
    expect(parseExactJson('['.repeat(5000) + ']'.repeat(5000))).toBeNull();
  });
});

describe('toBindingValue', () => {
  it('reads an array of objects as a list of rows and leaves out null and nested fields', () => {
    const value = toBindingValue(parseExactJson('[{"Qty": 3, "Price": 2.50, "Note": null, "Deep": {"x": 1}}]')!);
    expect(value).toMatchObject({ value: { t: 'list' } });
    const rows = (value as unknown as { value: { rows: ReadonlyMap<string, unknown>[] } }).value.rows;
    expect([...rows[0]!.keys()]).toEqual(['Qty', 'Price']);
  });

  it('gives the server codes: null is MissingValue, an object or a list of non-objects is TypeMismatch', () => {
    expect(toBindingValue({ kind: 'null' })).toEqual({ errorCode: 'MissingValue' });
    expect(toBindingValue(parseExactJson('{"a":1}')!)).toEqual({ errorCode: 'TypeMismatch' });
    expect(toBindingValue(parseExactJson('[1,2]')!)).toEqual({ errorCode: 'TypeMismatch' });
    expect(toBindingValue(parseExactJson('[{"a": 123456789012345678901234567890}]')!)).toEqual({ errorCode: 'NumberOutOfRange' });
  });
});

describe('parseSampleValue', () => {
  it('turns what a person types into values', () => {
    expect(parseSampleValue('')).toBeNull();
    expect(parseSampleValue('   ')).toBeNull();
    expect(parseSampleValue('12.50')).toMatchObject({ value: { t: 'number' } });
    expect(parseSampleValue('true')).toEqual({ value: { t: 'bool', v: true } });
    expect(parseSampleValue('hello world')).toEqual({ value: { t: 'text', v: 'hello world' } });
    expect(parseSampleValue('"12.50"')).toEqual({ value: { t: 'text', v: '12.50' } });
    expect(parseSampleValue('[{"Q": 1}]')).toMatchObject({ value: { t: 'list' } });
    expect(parseSampleValue('[oops')).toEqual({ errorCode: 'TypeMismatch' });
  });

  it('never reads a sample as an expression: text that looks like one stays text', () => {
    const bindings = new Map<string, BindingValue>([['x', parseSampleValue('1 + 2')!]]);
    expect(evaluateExpressions('a = join({{x}}, "!")', bindings).values[0]!.value).toEqual({ t: 'text', v: '1 + 2!' });
  });
});

describe('readCalculateOutput', () => {
  it('reads rows in order with numbers exactly as written, yes/no and ISO text', () => {
    const rows = readCalculateOutput('{"variance":-12.50,"big":12345678901234567890.123456789,"ok":true,"late":false,"due":"2026-01-31T00:00:00Z","note":"<b>hi</b>"}');
    expect(rows).toEqual([
      { name: 'variance', text: '-12.50', kind: 'number' },
      { name: 'big', text: '12345678901234567890.123456789', kind: 'number' },
      { name: 'ok', text: 'yes', kind: 'bool' },
      { name: 'late', text: 'no', kind: 'bool' },
      { name: 'due', text: '2026-01-31T00:00:00Z', kind: 'text' },
      { name: 'note', text: '<b>hi</b>', kind: 'text' },
    ]);
  });

  it('is null for text that is not a JSON object', () => {
    expect(readCalculateOutput('[1]')).toBeNull();
    expect(readCalculateOutput('nope')).toBeNull();
  });
});

describe('lineSegments (the editor colouring)', () => {
  it('keeps every character and colours names, numbers, text, bindings and words', () => {
    const line = 'total = round({{nodes.po.output.price}} * 2, 2) and true';
    const segments = lineSegments(line, null);
    expect(segments.map((s) => s.text).join('')).toBe(line);
    const kind = (text: string) => segments.find((s) => s.text.trim() === text)?.kind;
    expect(kind('total')).toBe('key');
    expect(kind('{{nodes.po.output.price}}')).toBe('keyword');
    expect(kind('round')).toBe('key');
    expect(kind('and')).toBe('keyword');
    expect(kind('true')).toBe('boolean');
  });

  it('marks the word the error column points at, and a past-the-end column marks the last character', () => {
    const line = 'a = foo + 1';
    expect(lineSegments(line, 5).filter((s) => s.error).map((s) => s.text).join('')).toBe('foo');
    expect(lineSegments(line, 40).filter((s) => s.error).map((s) => s.text).join('')).toBe('1');
    expect(lineSegments(line, 5).map((s) => s.text).join('')).toBe(line);
  });
});
