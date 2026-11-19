/**
 * File: schemaForm.ts
 * The model behind the simple property-list schema form (build-agent-contracts): a list of rows (name, type, required,
 * description) that round-trips to a JSON Schema object and back. It covers the common case on purpose: top-level properties,
 * plus ONE level of nesting (an object with its own properties, or a list of objects). Anything else a schema can say (enum,
 * $ref, allOf, patterns, formats, more depth) is NOT representable here: `schemaToRows` reports it as unsupported and the
 * editor sends the author to the JSON view, which is the escape hatch for everything. Nothing is ever dropped silently.
 * Pure functions, no React.
 */

/** A property type the form offers. */
export type FieldType = 'string' | 'number' | 'integer' | 'boolean' | 'object' | 'array';
/** The type of a list's items. */
export type ItemType = 'string' | 'number' | 'integer' | 'boolean' | 'object';

/** One row of the form. */
export interface FieldRow {
  /** A stable key for React (not part of the schema). */
  readonly key: number;
  readonly name: string;
  readonly type: FieldType;
  readonly required: boolean;
  readonly description: string;
  /** For a list: the item type. */
  readonly itemType: ItemType;
  /** For an object, or a list of objects: the nested rows (one level only; nested rows have none of their own). */
  readonly children: readonly FieldRow[];
}

/** What the form can make of a schema text. */
export type FormModel =
  | { readonly kind: 'rows'; readonly rows: readonly FieldRow[] }
  | { readonly kind: 'unsupported'; readonly reason: string }
  | { readonly kind: 'invalid'; readonly error: string };

/** The primitive types, offered at every level. */
export const PRIMITIVE_TYPES: readonly ItemType[] = ['string', 'number', 'integer', 'boolean'];
/** Types offered for a top-level row. */
export const TOP_LEVEL_TYPES: readonly FieldType[] = ['string', 'number', 'integer', 'boolean', 'object', 'array'];
/** Types offered for a nested row: no object inside an object (one level only). */
export const NESTED_TYPES: readonly FieldType[] = ['string', 'number', 'integer', 'boolean', 'array'];

let nextKey = 1;

/** Makes a new empty row. */
export function newRow(over: Partial<FieldRow> = {}): FieldRow {
  return { key: nextKey++, name: '', type: 'string', required: false, description: '', itemType: 'string', children: [], ...over };
}

/** True when a value is a plain object. */
function isObject(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

/** Lists the keys of `obj` that are not in `allowed`. */
function extraKeys(obj: Record<string, unknown>, allowed: readonly string[]): string[] {
  return Object.keys(obj).filter((k) => !allowed.includes(k));
}

/**
 * Reads the rows of an object schema's properties.
 * @param node An object schema node (type object, properties, required).
 * @param nested True when reading the children of a row, where an object property is not allowed.
 * @returns The rows, or a reason string when the node uses something the form cannot show.
 * @remarks Steps: allow only `type`, `properties` and `required` on the node; for each property allow only type, description, items (and properties and required on an object or a list of objects); an enum, $ref or unknown type is unsupported; a nested object inside a nested object is unsupported.
 */
function readProperties(node: Record<string, unknown>, nested: boolean): FieldRow[] | string {
  const props = node['properties'];
  if (props !== undefined && !isObject(props)) return 'properties is not an object';
  const required = Array.isArray(node['required']) ? node['required'].filter((r): r is string => typeof r === 'string') : [];
  const rows: FieldRow[] = [];
  for (const [name, raw] of Object.entries(props ?? {})) {
    if (!isObject(raw)) return `property "${name}" is not a schema object`;
    const type = raw['type'];
    if (typeof type !== 'string' || !TOP_LEVEL_TYPES.includes(type as FieldType)) return `property "${name}" has no simple type`;
    const allowed = ['type', 'description', ...(type === 'array' ? ['items'] : []), ...(type === 'object' ? ['properties', 'required'] : [])];
    const extras = extraKeys(raw, allowed);
    if (extras.length > 0) return `property "${name}" uses ${extras.join(', ')}`;
    if (raw['description'] !== undefined && typeof raw['description'] !== 'string') return `property "${name}" has a description that is not text`;
    let itemType: ItemType = 'string';
    let children: FieldRow[] = [];
    if (type === 'object') {
      if (nested) return `property "${name}" is an object inside an object (the form shows one level)`;
      const sub = readProperties(raw, true);
      if (typeof sub === 'string') return sub;
      children = sub;
    } else if (type === 'array') {
      const items = raw['items'];
      if (!isObject(items) || typeof items['type'] !== 'string') return `list "${name}" has no simple item type`;
      const it = items['type'];
      if (it === 'object') {
        if (nested) return `list "${name}" holds objects inside an object (the form shows one level)`;
        if (extraKeys(items, ['type', 'properties', 'required']).length > 0) return `the items of "${name}" use more than type, properties and required`;
        const sub = readProperties(items, true);
        if (typeof sub === 'string') return sub;
        children = sub;
        itemType = 'object';
      } else if (PRIMITIVE_TYPES.includes(it as ItemType)) {
        if (extraKeys(items, ['type']).length > 0) return `the items of "${name}" use more than a type`;
        itemType = it as ItemType;
      } else {
        return `list "${name}" has items the form cannot show`;
      }
    }
    rows.push(newRow({ name, type: type as FieldType, required: required.includes(name), description: typeof raw['description'] === 'string' ? raw['description'] : '', itemType, children }));
  }
  return rows;
}

/**
 * Reads a schema text into form rows.
 * @param text The schema text; blank means no schema.
 * @returns `rows` (empty for blank text), `invalid` when the text is not a JSON object, or `unsupported` with the first reason the form cannot show it.
 * @remarks Steps: parse; the root must be `type: object` with only type, properties and required; then read the properties as above.
 */
export function schemaToRows(text: string): FormModel {
  if (text.trim() === '') return { kind: 'rows', rows: [] };
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch (e) {
    return { kind: 'invalid', error: `Not valid JSON: ${e instanceof Error ? e.message : 'parse error'}.` };
  }
  if (!isObject(value)) return { kind: 'invalid', error: 'A schema must be a JSON object.' };
  if (value['type'] !== 'object') return { kind: 'unsupported', reason: 'the top level is not an object schema' };
  const extras = extraKeys(value, ['type', 'properties', 'required']);
  if (extras.length > 0) return { kind: 'unsupported', reason: `the top level uses ${extras.join(', ')}` };
  const rows = readProperties(value, false);
  return typeof rows === 'string' ? { kind: 'unsupported', reason: rows } : { kind: 'rows', rows };
}

/** Builds the object schema of a list of rows (blank-named rows are skipped). */
function objectSchemaOf(rows: readonly FieldRow[]): Record<string, unknown> {
  const properties: Record<string, unknown> = Object.create(null) as Record<string, unknown>;
  const required: string[] = [];
  for (const row of rows) {
    const name = row.name.trim();
    if (name === '') continue;
    const prop: Record<string, unknown> = { type: row.type };
    if (row.description.trim() !== '') prop['description'] = row.description.trim();
    if (row.type === 'object') {
      const sub = objectSchemaOf(row.children);
      prop['properties'] = sub['properties'];
      if (sub['required']) prop['required'] = sub['required'];
    } else if (row.type === 'array') {
      prop['items'] = row.itemType === 'object' ? { type: 'object', ...objectSchemaOf(row.children) } : { type: row.itemType };
    }
    properties[name] = prop;
    if (row.required) required.push(name);
  }
  return required.length > 0 ? { properties, required } : { properties };
}

/**
 * Builds the schema text for a list of rows.
 * @param rows The rows.
 * @returns Pretty-printed JSON Schema (`{ "type": "object", "properties": ..., "required": [...] }`), or empty text when no row has a name (no schema).
 */
export function rowsToSchemaText(rows: readonly FieldRow[]): string {
  if (!rows.some((r) => r.name.trim() !== '')) return '';
  return JSON.stringify({ type: 'object', ...objectSchemaOf(rows) }, null, 2);
}

/**
 * Finds problems in the rows the schema text cannot show.
 * @param rows The rows.
 * @returns A sentence for each repeated or blank-but-configured name; empty when fine.
 */
export function rowProblems(rows: readonly FieldRow[]): string[] {
  const problems: string[] = [];
  const check = (list: readonly FieldRow[], where: string) => {
    const seen = new Set<string>();
    for (const r of list) {
      const name = r.name.trim();
      if (name === '') {
        if (r.description.trim() !== '' || r.required) problems.push(`${where}a row has settings but no name.`);
        continue;
      }
      if (name === '__proto__' || name === 'constructor' || name === 'prototype') problems.push(`${where}the name "${name}" is reserved; choose another.`);
      if (seen.has(name)) problems.push(`${where}the name "${name}" is used twice.`);
      seen.add(name);
      check(r.children, `In "${name}": `);
    }
  };
  check(rows, '');
  return problems;
}

/**
 * Checks schema text for syntax before it is sent.
 * @param text The schema text; blank means no schema and is fine.
 * @param requireObjectRoot True for an input schema, whose top level must be `"type": "object"`.
 * @returns A sentence, or null when the text is blank or a JSON object (and an object schema when required). The server re-validates the schema as JSON Schema.
 */
export function schemaTextProblem(text: string, requireObjectRoot: boolean): string | null {
  if (text.trim() === '') return null;
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch (e) {
    return `Not valid JSON: ${e instanceof Error ? e.message : 'parse error'}.`;
  }
  if (!isObject(value)) return 'A schema must be a JSON object.';
  if (requireObjectRoot && value['type'] !== 'object') return 'The top level of an input schema must be an object schema ("type": "object").';
  return null;
}
