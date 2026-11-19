// File: transformMapping.ts
// Client-side reading of the Map Data node's Mapping text (data.transform, build-agent-contracts). Mirrors the limits
// the server enforces (64 KB, 300 values, 8 levels deep) so a problem is shown while typing; the server re-checks at
// save and at promotion and stays the authority. Also gives the top-level keys, which are the node's output fields.
//
// Mapping semantics (server): objects map to objects and arrays to arrays; a string that is exactly one binding keeps
// its JSON type, any other string is text; numbers, booleans and null are literals; {"$optional": "{{...}}"} omits the
// field when the path is missing or null. This file only checks the SHAPE; binding paths are checked by validateBindings.

/** Largest Mapping text in bytes (mirrors the server). */
export const MAX_MAPPING_BYTES = 64 * 1024;
/** Most values one Mapping may hold. */
export const MAX_MAPPING_VALUES = 300;
/** Deepest nesting of objects and lists. */
export const MAX_MAPPING_DEPTH = 8;

/** The outcome of reading a Mapping text. */
export type MappingParse = { readonly ok: true; readonly value: Readonly<Record<string, unknown>> } | { readonly ok: false; readonly error: string };

/**
 * Parses a Mapping text and checks its shape and size.
 * @param text The property value.
 * @returns The parsed object, or one author-readable sentence.
 * @remarks
 * Steps:
 * 1. Refuse text over the byte limit, and text that is not JSON.
 * 2. The top level must be an object.
 * 3. Walk every value: count them (limit) and track depth (limit).
 */
export function parseMapping(text: string): MappingParse {
  if (new TextEncoder().encode(text).length > MAX_MAPPING_BYTES) return { ok: false, error: `The mapping is larger than ${MAX_MAPPING_BYTES / 1024} KB.` };
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch (e) {
    return { ok: false, error: `The mapping is not valid JSON: ${e instanceof Error ? e.message : 'parse error'}.` };
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return { ok: false, error: 'The mapping must be a JSON object, for example {"total": "{{nodes.extract.output.result.total}}"}.' };
  let count = 0;
  let tooDeep = false;
  const walk = (v: unknown, depth: number): void => {
    count++;
    if (depth > MAX_MAPPING_DEPTH) tooDeep = true;
    if (Array.isArray(v)) v.forEach((x) => walk(x, depth + 1));
    else if (typeof v === 'object' && v !== null) Object.values(v).forEach((x) => walk(x, depth + 1));
  };
  walk(value, 1);
  if (tooDeep) return { ok: false, error: `The mapping is nested deeper than ${MAX_MAPPING_DEPTH} levels.` };
  if (count > MAX_MAPPING_VALUES) return { ok: false, error: `The mapping holds more than ${MAX_MAPPING_VALUES} values.` };
  return { ok: true, value: value as Record<string, unknown> };
}

/**
 * Names the top-level keys of a Mapping with the JSON type each value produces.
 * @param text The property value.
 * @returns One entry per key; empty when the text is blank or not a valid mapping.
 * @remarks A string that is exactly one binding keeps its source's type, which is not known here, so it is labelled 'string' (for the picker's label only).
 */
export function mappingOutputKeys(text: string | undefined): { key: string; type: 'string' | 'number' | 'boolean' | 'object' | 'array' }[] {
  if (!text || text.trim() === '') return [];
  const parsed = parseMapping(text);
  if (!parsed.ok) return [];
  return Object.entries(parsed.value).map(([key, v]) => ({
    key,
    type: Array.isArray(v) ? 'array' : typeof v === 'object' && v !== null ? 'object' : typeof v === 'number' ? 'number' : typeof v === 'boolean' ? 'boolean' : 'string',
  }));
}

/** The key that marks an optional leaf: {"$optional": "{{...}}"}. */
export const OPTIONAL_KEY = '$optional';

/**
 * Reads one mapping or input-binding leaf as text, seeing through an {"$optional": "..."} wrapper.
 * @param value The leaf.
 * @returns The string and whether it was wrapped as optional, or null when the leaf is not a string (or a wrapper of one).
 */
export function leafText(value: unknown): { text: string; optional: boolean } | null {
  if (typeof value === 'string') return { text: value, optional: false };
  if (typeof value === 'object' && value !== null && !Array.isArray(value)) {
    const keys = Object.keys(value);
    const inner = (value as Record<string, unknown>)[OPTIONAL_KEY];
    if (keys.length === 1 && typeof inner === 'string') return { text: inner, optional: true };
  }
  return null;
}
