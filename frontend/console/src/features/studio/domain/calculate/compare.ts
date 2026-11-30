// File: compare.ts
// The one definition of how two values compare (TypeScript port of ValueComparer.cs; GRAMMAR section 4). number/number numerically, text/text ordinal by UTF-16 code unit
// (case-sensitive unless asked), bool only == and !=, date by instant, date with ISO text, anything else a TypeMismatch. Never throws; the result carries a code.

import { cmpDec, parseDec } from './decimal';
import { parseIsoDate } from './dates';
import type { Value } from './values';

/** A comparison operator. */
export type CompareOp = 'Eq' | 'Ne' | 'Lt' | 'Le' | 'Gt' | 'Ge';

/** Switches for the comparison rules; the default is the engine's own rules. */
export interface CompareOptions {
  readonly ignoreCase?: boolean;
  readonly coerceNumericText?: boolean;
}

/** The outcome of a comparison. */
export type CompareResult = { readonly ok: true; readonly value: boolean } | { readonly ok: false; readonly errorCode: string };

/** Ordinal comparison of two strings by UTF-16 code unit. */
function ordinal(a: string, b: string): number {
  const n = Math.min(a.length, b.length);
  for (let i = 0; i < n; i++) {
    const d = a.charCodeAt(i) - b.charCodeAt(i);
    if (d !== 0) return d < 0 ? -1 : 1;
  }
  return a.length === b.length ? 0 : a.length < b.length ? -1 : 1;
}

/** True for one character of whitespace (JavaScript's own whitespace set plus U+0085). */
function isWhite(ch: string): boolean {
  return ch === '\u0085' || ch.trim() === '';
}

/** Trims the whitespace the C# default Trim removes (used only for the Decision's numeric-text coercion). */
function trimWhite(text: string): string {
  let start = 0;
  let end = text.length;
  while (start < end && isWhite(text[start]!)) start++;
  while (end > start && isWhite(text[end - 1]!)) end--;
  return text.slice(start, end);
}

/**
 * Compares two values with an operator.
 * @param left The left value.
 * @param right The right value.
 * @param op The operator.
 * @param options Optional switches.
 * @returns The answer, or a failure with a reason code.
 * @remarks Steps: pick the rule by the pair of types; reduce the pair to one ordering sign (or an equality flag for bool); apply the operator to the sign. A pair with no rule fails with TypeMismatch.
 */
export function compareValues(left: Value, right: Value, op: CompareOp, options: CompareOptions = {}): CompareResult {
  let s: number;
  if (left.t === 'number' && right.t === 'number') s = cmpDec(left.n, right.n);
  else if (left.t === 'text' && right.t === 'text') {
    s = options.ignoreCase ? ordinal(left.v.toUpperCase(), right.v.toUpperCase()) : ordinal(left.v, right.v);
  } else if (left.t === 'bool' && right.t === 'bool') {
    if (op !== 'Eq' && op !== 'Ne') return { ok: false, errorCode: 'TypeMismatch' };
    s = left.v === right.v ? 0 : 1;
  } else if (left.t === 'date' && right.t === 'date') s = left.ms < right.ms ? -1 : left.ms > right.ms ? 1 : 0;
  else if (left.t === 'date' && right.t === 'text') {
    const d = parseIsoDate(right.v);
    if (d === null) return { ok: false, errorCode: 'TypeMismatch' };
    s = left.ms < d ? -1 : left.ms > d ? 1 : 0;
  } else if (left.t === 'text' && right.t === 'date') {
    const d = parseIsoDate(left.v);
    if (d === null) return { ok: false, errorCode: 'TypeMismatch' };
    s = d < right.ms ? -1 : d > right.ms ? 1 : 0;
  } else if (left.t === 'number' && right.t === 'text' && options.coerceNumericText) {
    const n = parseDec(trimWhite(right.v), true);
    if (n === null) return { ok: false, errorCode: 'TypeMismatch' };
    s = cmpDec(left.n, n);
  } else if (left.t === 'text' && right.t === 'number' && options.coerceNumericText) {
    const n = parseDec(trimWhite(left.v), true);
    if (n === null) return { ok: false, errorCode: 'TypeMismatch' };
    s = cmpDec(n, right.n);
  } else {
    return { ok: false, errorCode: 'TypeMismatch' };
  }
  const answer = op === 'Eq' ? s === 0 : op === 'Ne' ? s !== 0 : op === 'Lt' ? s < 0 : op === 'Le' ? s <= 0 : op === 'Gt' ? s > 0 : s >= 0;
  return { ok: true, value: answer };
}
