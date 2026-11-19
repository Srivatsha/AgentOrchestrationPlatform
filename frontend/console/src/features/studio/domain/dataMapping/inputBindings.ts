// File: inputBindings.ts
// Reads and edits the agent.invoke InputBindings text (build-agent-contracts) one input field at a time, so the typed input
// editor can show a row per input property and still store exactly the JSON object the server evaluates. Pure functions.
//
// InputBindings is a JSON object: each key is an input field name, each value a binding ("{{nodes.x.output.result.total}}", which
// keeps its type), a literal (text, number, true/false, list, object) or {"$optional": "{{...}}"}, which leaves the field out when
// the path is missing or null. Keys the schema does not declare are preserved untouched.

import { leafText, OPTIONAL_KEY } from './transformMapping';
import type { SchemaType } from './schemaPaths';

/** Names that must never be used as an object key when editing (they would reach the prototype chain). */
const UNSAFE_KEYS: ReadonlySet<string> = new Set(['__proto__', 'constructor', 'prototype']);

/** Reads InputBindings text. */
export type InputBindingsRead = { readonly ok: true; readonly value: Readonly<Record<string, unknown>> } | { readonly ok: false; readonly error: string };

/**
 * Parses InputBindings text.
 * @param text The property value; blank means no bindings yet.
 * @returns The object (empty for blank text), or a sentence when the text is not a JSON object.
 */
export function readInputBindings(text: string | undefined): InputBindingsRead {
  if (text === undefined || text.trim() === '') return { ok: true, value: {} };
  try {
    const value: unknown = JSON.parse(text);
    if (typeof value !== 'object' || value === null || Array.isArray(value)) return { ok: false, error: 'The input fields must be a JSON object.' };
    return { ok: true, value: value as Record<string, unknown> };
  } catch (e) {
    return { ok: false, error: `The input fields are not valid JSON: ${e instanceof Error ? e.message : 'parse error'}.` };
  }
}

/** How one field's stored value is shown in its row. */
export interface FieldDisplay {
  /** The text in the row's box: a string as is, any other literal as JSON. */
  readonly text: string;
  /** True when the value is wrapped as {"$optional": ...}. */
  readonly optional: boolean;
}

/**
 * Describes a stored value for its row.
 * @param value The stored value, or undefined when the field is not set.
 * @returns Empty text for an unset field; the string (seen through an $optional wrapper) for text and bindings; JSON text for other literals.
 */
export function displayOf(value: unknown): FieldDisplay {
  if (value === undefined) return { text: '', optional: false };
  const leaf = leafText(value);
  if (leaf) return { text: leaf.text, optional: leaf.optional };
  return { text: JSON.stringify(value), optional: false };
}

/**
 * Turns what the author typed into the value to store.
 * @param text The row's text.
 * @param type The input property's type, when the schema says.
 * @returns The value: a number or boolean when the field is typed so and the text is one; a parsed object or list for an object or array field when the text is JSON; otherwise the text itself (a binding stays a string so it keeps its source type at run time).
 */
export function valueFromText(text: string, type: SchemaType | undefined): unknown {
  const t = text.trim();
  if ((type === 'number' || type === 'integer') && /^-?\d+(\.\d+)?$/.test(t)) return Number(t);
  if (type === 'boolean' && (t === 'true' || t === 'false')) return t === 'true';
  if ((type === 'object' || type === 'array') && (t.startsWith('{') || t.startsWith('[')) && !t.startsWith('{{')) {
    try {
      return JSON.parse(t) as unknown;
    } catch {
      return text;
    }
  }
  return text;
}

/**
 * Sets, changes or clears one field and returns the new InputBindings text.
 * @param text The current property value.
 * @param order The schema's property names, which decide key order (keys it does not name keep their place after them).
 * @param name The field.
 * @param rawText What the author typed; empty clears the field.
 * @param type The field's declared type.
 * @param optional Whether to wrap the value as {"$optional": ...} (only applies to a text value).
 * @returns The new text (pretty-printed), or the original text unchanged when it is not a JSON object (the editor shows that problem) or the field name is __proto__, constructor or prototype.
 * @remarks Steps: refuse an unsafe field name; parse; copy into a prototype-less object; set or delete the key; wrap in $optional when asked and the value is a string; rebuild (also prototype-less) with schema-ordered keys then the rest, testing keys by own-property check; an empty object becomes empty text.
 */
export function setInputField(text: string, order: readonly string[], name: string, rawText: string, type: SchemaType | undefined, optional: boolean): string {
  const read = readInputBindings(text);
  if (!read.ok || UNSAFE_KEYS.has(name)) return text;
  const has = (o: object, k: string): boolean => Object.prototype.hasOwnProperty.call(o, k);
  const next: Record<string, unknown> = Object.assign(Object.create(null) as Record<string, unknown>, read.value);
  if (rawText.trim() === '') {
    delete next[name];
  } else {
    const value = valueFromText(rawText, type);
    next[name] = optional && typeof value === 'string' ? { [OPTIONAL_KEY]: value } : value;
  }
  const ordered: Record<string, unknown> = Object.create(null) as Record<string, unknown>;
  for (const key of order) if (has(next, key)) ordered[key] = next[key];
  for (const key of Object.keys(next)) if (!has(ordered, key)) ordered[key] = next[key];
  return Object.keys(ordered).length === 0 ? '' : JSON.stringify(ordered, null, 2);
}
