// File: values.ts
// The value model of the Calculate engine (TypeScript port of ExprValue.cs): number (exact Dec), text, bool, date (integer ms since the epoch, UTC) and list
// (rows of named scalar values, which only a binding can supply). Plain immutable objects; no class hierarchy, no prototype tricks.

import { decToString, type Dec } from './decimal';
import { formatIsoDate } from './dates';

/** A scalar value (what a line can produce and a row field can hold). */
export type Scalar =
  | { readonly t: 'number'; readonly n: Dec }
  | { readonly t: 'text'; readonly v: string }
  | { readonly t: 'bool'; readonly v: boolean }
  | { readonly t: 'date'; readonly ms: number };

/** One row of a list: field name to scalar. */
export type Row = ReadonlyMap<string, Scalar>;

/** A value: a scalar or a list of rows. */
export type Value = Scalar | { readonly t: 'list'; readonly rows: readonly Row[] };

/** The type of a value, or 'any' for the static check when it cannot be known before a run. */
export type ExprType = 'number' | 'text' | 'bool' | 'date' | 'list' | 'any';

/** Creates a number value. */
export function numV(n: Dec): Scalar {
  return { t: 'number', n };
}

/** Creates a text value. */
export function textV(v: string): Scalar {
  return { t: 'text', v };
}

/** Creates a bool value. */
export function boolV(v: boolean): Scalar {
  return { t: 'bool', v };
}

/** Creates a date value from milliseconds since the epoch. */
export function dateV(ms: number): Scalar {
  return { t: 'date', ms };
}

/**
 * The canonical text of a value: normalized number text, the text itself, true or false, or ISO 8601 UTC for a date.
 * @param v The value.
 * @returns The canonical text (a list renders as its row count, diagnostic use only).
 */
export function canonical(v: Value): string {
  switch (v.t) {
    case 'number': return decToString(v.n);
    case 'text': return v.v;
    case 'bool': return v.v ? 'true' : 'false';
    case 'date': return formatIsoDate(v.ms);
    default: return `[list of ${v.rows.length} rows]`;
  }
}

/** What a binding reference resolved to: a value, or a stable reason code when it could not be turned into one. */
export type BindingValue = { readonly value: Value } | { readonly errorCode: string };

/** One named result of a Calculate evaluation. */
export interface NamedValue {
  readonly name: string;
  readonly value: Scalar;
}
