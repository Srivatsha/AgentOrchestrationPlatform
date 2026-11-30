// File: expressionVectors.test.ts
// Runs EVERY vector of the shared file src/Expressions/test-vectors/expression-vectors.json (the same file the C# engine runs) against the TypeScript port: evaluate vectors
// (values, or the failure with line, code, column, message and suggestion character for character, or the generated-input counts and samples) and validate vectors (the static
// check per line). The file is read directly from the repository, so a change on either side fails here, not silently. Also checks the message rules of GRAMMAR section 9.

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import { makeDec, parseDec } from './decimal';
import { evaluateExpressions, parseExpressions } from './engine';
import { jsonTextToBinding } from './exactJson';
import { boolV, canonical, numV, textV, type BindingValue, type Row, type Scalar } from './values';

interface TypedValue {
  type?: string;
  value?: unknown;
  repeat?: number;
  unit?: string;
  row?: Record<string, TypedValue>;
  error?: string;
  json?: string;
  jsonConcat?: Part[];
}
/** One part of a concat: text, a repeated unit, or one UTF-16 code unit by number. */
type Part = string | { repeat: string; count: number } | { codeUnit: number };
type LineItem = string | { concat: Part[] } | { lines: { count: number; template?: string; templateConcat?: Part[] } };
interface Vector {
  name: string;
  kind?: string;
  lines: LineItem[];
  bindings?: Record<string, TypedValue>;
  expected: {
    values?: Record<string, { type: string; value: string | boolean }>;
    error?: { line: number; code: string; column: number; message: string; suggestion: string | null };
    count?: number;
    samples?: Record<string, { type: string; value: string | boolean }>;
    lengths?: Record<string, number>;
    lines?: { line: number; name: string | null; type: string | null; error: string | null; column?: number; message?: string; suggestion?: string | null }[];
  };
}

/** The repository's vector file, found from the Console folder vitest runs in (frontend/console). */
const vectorPath = resolve(process.cwd(), '../../src/Expressions/test-vectors/expression-vectors.json');
const vectors = JSON.parse(readFileSync(vectorPath, 'utf8')) as Vector[];
/** The sibling file that pins the exact counts, so a vector cannot be dropped silently. */
const meta = JSON.parse(readFileSync(resolve(process.cwd(), '../../src/Expressions/test-vectors/expression-vectors.meta.json'), 'utf8')) as { vectorCount: number; evaluateCount: number; validateCount: number };

/** Builds one text from concat parts (strings, repeated units, code units). */
function concatParts(parts: Part[]): string {
  return parts.map((p) => (typeof p === 'string' ? p : 'codeUnit' in p ? String.fromCharCode(p.codeUnit) : p.repeat.repeat(p.count))).join('');
}

/** Expands one line item (a string or a generator) into physical lines. */
function expandLines(items: LineItem[]): string[] {
  const out: string[] = [];
  for (const item of items) {
    if (typeof item === 'string') out.push(item);
    else if ('concat' in item) out.push(concatParts(item.concat));
    else {
      const template = item.lines.templateConcat !== undefined ? concatParts(item.lines.templateConcat) : item.lines.template!;
      for (let i = 1; i <= item.lines.count; i++) out.push(template.split('{i}').join(String(i)));
    }
  }
  return out;
}

/** Converts a typed scalar of the vector file to an engine scalar. */
function toScalar(v: TypedValue): Scalar {
  if (v.type === 'number') return numV(parseDec(String(v.value), true)!);
  if (v.type === 'text') return textV(v.repeat !== undefined ? v.unit!.repeat(v.repeat) : String(v.value));
  if (v.type === 'bool') return boolV(v.value === true);
  throw new Error('unknown scalar type ' + String(v.type));
}

/** Converts a typed binding of the vector file to a binding value. */
function toBinding(v: TypedValue): BindingValue {
  if (v.error !== undefined) return { errorCode: v.error };
  if (v.json !== undefined) return jsonTextToBinding(v.json);
  if (v.jsonConcat !== undefined) return jsonTextToBinding(concatParts(v.jsonConcat));
  if (v.type === 'list') {
    const makeRow = (r: Record<string, TypedValue>): Row => new Map(Object.entries(r).map(([k, c]) => [k, toScalar(c)] as const));
    if (v.repeat !== undefined) {
      const row = makeRow(v.row ?? {});
      return { value: { t: 'list', rows: Array.from({ length: v.repeat }, () => row) } };
    }
    return { value: { t: 'list', rows: (v.value as Record<string, TypedValue>[]).map(makeRow) } };
  }
  return { value: toScalar(v) };
}

/** The expected value in the vector's own comparison form: canonical text, or a boolean for bool. */
function shown(v: Scalar): string | boolean {
  return v.t === 'bool' ? v.v : canonical(v);
}

describe('shared expression vectors (C# and TypeScript agree)', () => {
  const evaluate = vectors.filter((v) => v.kind !== 'validate');
  const validate = vectors.filter((v) => v.kind === 'validate');

  it('loads the whole vector file, with the exact counts of the meta file (726, 714 evaluate, 12 validate)', () => {
    expect(meta).toEqual({ vectorCount: 726, evaluateCount: 714, validateCount: 12 });
    expect(vectors.length).toBe(meta.vectorCount);
    expect(evaluate.length).toBe(meta.evaluateCount);
    expect(validate.length).toBe(meta.validateCount);
  });

  it.each(evaluate.map((v) => [v.name, v] as const))('evaluate: %s', (_name, v) => {
    const lines = expandLines(v.lines);
    const bindings = new Map<string, BindingValue>();
    for (const [ref, typed] of Object.entries(v.bindings ?? {})) bindings.set(ref, toBinding(typed));
    const result = evaluateExpressions(lines.join('\n'), bindings);
    const e = v.expected;
    if (e.error) {
      expect(result.succeeded).toBe(false);
      const f = result.failure!;
      expect({ line: f.line, code: f.code, column: f.column, message: f.message, suggestion: f.suggestion }).toEqual(e.error);
      // GRAMMAR section 9: starts with "Line n: ", is one line, and the suggestion is the last sentence.
      expect(f.message.startsWith(`Line ${f.line}: `)).toBe(true);
      expect(f.message.includes('\n')).toBe(false);
      if (f.suggestion !== null) expect(f.message.endsWith(f.suggestion)).toBe(true);
    } else if (e.values) {
      expect(result.failure?.message).toBeUndefined();
      expect(result.values.map((x) => x.name)).toEqual(Object.keys(e.values));
      for (const named of result.values) {
        const want = e.values[named.name]!;
        expect(named.value.t).toBe(want.type);
        expect(shown(named.value)).toBe(want.value);
      }
    } else {
      expect(result.failure?.message).toBeUndefined();
      expect(result.values.length).toBe(e.count);
      for (const [name, want] of Object.entries(e.samples ?? {})) {
        const got = result.values.find((x) => x.name === name)!;
        expect(got.value.t).toBe(want.type);
        expect(shown(got.value)).toBe(want.value);
      }
      for (const [name, length] of Object.entries(e.lengths ?? {})) {
        const got = result.values.find((x) => x.name === name)!.value;
        expect(got.t === 'text' ? got.v.length : -1).toBe(length);
      }
    }
  });

  it.each(validate.map((v) => [v.name, v] as const))('validate: %s', (_name, v) => {
    const result = parseExpressions(expandLines(v.lines));
    const got = result.diagnostics.map((d) => {
      const base = { line: d.line, name: d.name, type: d.outputType, error: d.error?.code ?? null };
      return d.error ? { ...base, column: d.error.column, message: d.error.message, suggestion: d.error.suggestion } : base;
    });
    expect(got).toEqual(v.expected.lines);
  });

  it('keeps the number helper in range checks exact', () => {
    expect(makeDec(10n ** 28n, 0)).toBeNull();
    expect(makeDec(10n ** 28n - 1n, 0)).not.toBeNull();
  });
});
