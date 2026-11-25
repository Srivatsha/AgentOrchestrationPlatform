/**
 * File: schemaForm.ts
 * The model behind the schema FIELD LIST (build-agent-contracts, widened by build-console-polish): a list of rows (name, type,
 * required, description, plus allowed values, pattern, length and number limits, and nested fields to any depth) that round-trips
 * to a JSON Schema object and back WITHOUT LOSING ANYTHING. Every keyword the rows do not edit (`$schema`, `title` on a property,
 * `format`, `minItems`, `$ref`, `anyOf`, `$defs`, ...) is kept on its row or on the root as written, in its original key order, and is
 * written back unchanged, so opening a starter template's schema in the list and saving it again produces the same JSON.
 * The list can show every schema whose top level is an object schema; only a schema that is not an object schema, or is not
 * made of schema objects, is reported as `unsupported` (the JSON view under Advanced is the escape hatch for those).
 * Pure functions, no React.
 */

/** A property type the list offers. `any` is a property with no `type` (or one the list cannot name): it accepts any value. */
export type FieldType = 'string' | 'number' | 'integer' | 'boolean' | 'object' | 'array' | 'any';
/** The type of a list's items. */
export type ItemType = 'string' | 'number' | 'integer' | 'boolean' | 'object' | 'any';

/** What is kept of a schema node beyond what a row edits: untouched keywords, their order, and the `required` bookkeeping. */
export interface NodeMeta {
  /** Keywords the list does not edit, kept as written. */
  readonly extra: Readonly<Record<string, unknown>>;
  /** The node's original key order, so a write-back keeps it. Empty for a node made in the list. */
  readonly keyOrder: readonly string[];
  /** The original `required` list, in order (names, including any that match no property). */
  readonly requiredOrder: readonly string[];
  /** Names in `required` that matched no property when the node was read: kept as written. */
  readonly orphanRequired: readonly string[];
}

/** One row of the list. */
export interface FieldRow {
  /** A stable key for React (not part of the schema). */
  readonly key: number;
  readonly name: string;
  readonly type: FieldType;
  readonly required: boolean;
  readonly description: string;
  /** For a list: the item type. */
  readonly itemType: ItemType;
  /** For an object, or a list of objects: the nested rows (any depth). */
  readonly children: readonly FieldRow[];
  /** The value may also be null (`"type": ["string", "null"]`). */
  readonly nullable: boolean;
  /** The allowed values, as text; null when any value is allowed. */
  readonly enumValues: readonly string[] | null;
  /** Text rules (string type): a pattern, and a shortest and longest length, as text ('' = none). */
  readonly pattern: string;
  readonly minLength: string;
  readonly maxLength: string;
  /** Number rules (number and integer types): a smallest and largest value, as text ('' = none). */
  readonly minimum: string;
  readonly maximum: string;
  /** An object that refuses fields it does not list (`additionalProperties: false`). */
  readonly closed: boolean;
  /** What is kept of this property's own schema node. */
  readonly meta: NodeMeta;
  /** For a list: false when the schema gave no `items` (so none is written back). */
  readonly hasItems: boolean;
  /** For a list: what is kept of its `items` node. */
  readonly itemMeta: NodeMeta;
  /** For a list of objects: the item object refuses unlisted fields. */
  readonly itemClosed: boolean;
}

/** What is kept of the whole schema: its title, whether it refuses unlisted fields, and everything else as written. */
export interface RootMeta {
  readonly title: string;
  readonly closed: boolean;
  readonly meta: NodeMeta;
}

/** What the list can make of a schema text. */
export type FormModel =
  | { readonly kind: 'rows'; readonly rows: readonly FieldRow[]; readonly root: RootMeta }
  | { readonly kind: 'unsupported'; readonly reason: string }
  | { readonly kind: 'invalid'; readonly error: string };

/** The primitive types, offered at every level. */
export const PRIMITIVE_TYPES: readonly ItemType[] = ['string', 'number', 'integer', 'boolean'];
/** Types offered for a row, at any depth. */
export const FIELD_TYPES: readonly FieldType[] = ['string', 'number', 'integer', 'boolean', 'object', 'array', 'any'];
/** Types offered for a top-level row (kept for callers: the same list as every depth now). */
export const TOP_LEVEL_TYPES: readonly FieldType[] = FIELD_TYPES;
/** Types offered for a nested row (nesting is no longer limited to one level). */
export const NESTED_TYPES: readonly FieldType[] = FIELD_TYPES;
/** Types offered for the items of a list. */
export const ITEM_TYPES: readonly ItemType[] = ['string', 'number', 'integer', 'boolean', 'object', 'any'];

/** A node with nothing kept (a node made in the list). */
export const EMPTY_META: NodeMeta = { extra: {}, keyOrder: [], requiredOrder: [], orphanRequired: [] };
/** A root with nothing kept. */
export const EMPTY_ROOT: RootMeta = { title: '', closed: false, meta: EMPTY_META };

let nextKey = 1;

/**
 * Makes a new empty row.
 * @param over Fields to set; the rest are the defaults (an optional string called nothing).
 * @returns The row.
 */
export function newRow(over: Partial<FieldRow> = {}): FieldRow {
  return {
    key: nextKey++,
    name: '',
    type: 'string',
    required: false,
    description: '',
    itemType: 'string',
    children: [],
    nullable: false,
    enumValues: null,
    pattern: '',
    minLength: '',
    maxLength: '',
    minimum: '',
    maximum: '',
    closed: false,
    meta: EMPTY_META,
    hasItems: true,
    itemMeta: EMPTY_META,
    itemClosed: false,
    ...over,
  };
}

/** True when a value is a plain object. */
function isObject(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

/** True when a value is a finite number. */
function isNum(v: unknown): v is number {
  return typeof v === 'number' && Number.isFinite(v);
}

/** Copies an object into one with no prototype, so a key such as `__proto__` is just a key. */
function bare(o: Record<string, unknown>): Record<string, unknown> {
  const out = Object.create(null) as Record<string, unknown>;
  for (const [k, v] of Object.entries(o)) out[k] = v;
  return out;
}

/** Reads the object body of a node (its `properties` and `required`) into rows, or a reason it cannot. */
function readBody(node: Record<string, unknown>): { rows: FieldRow[]; requiredOk: boolean; requiredOrder: string[]; orphan: string[] } | string {
  const props = node['properties'];
  if (props !== undefined && !isObject(props)) return 'properties is not an object';
  const rawReq = node['required'];
  const requiredOk = Array.isArray(rawReq) && rawReq.every((r) => typeof r === 'string');
  const requiredOrder = requiredOk ? (rawReq as string[]) : [];
  const rows: FieldRow[] = [];
  for (const [name, raw] of Object.entries(props ?? {})) {
    if (!isObject(raw)) return `property "${name}" is not a schema object`;
    const row = readProperty(name, raw, requiredOrder.includes(name));
    if (typeof row === 'string') return row;
    rows.push(row);
  }
  const orphan = requiredOrder.filter((r) => !(props !== undefined && Object.prototype.hasOwnProperty.call(props, r)));
  return { rows, requiredOk, requiredOrder, orphan };
}

/**
 * Reads one property into a row.
 * @param name The property name.
 * @param raw The property's schema object.
 * @param required Whether the parent's `required` names it.
 * @returns The row, or a reason the list cannot show it.
 * @remarks
 * Steps:
 * 1. Start from a copy of the node as the kept keywords; every keyword the row edits is taken out of that copy as it is read.
 * 2. A recognised `type` (or `[type, "null"]`) becomes the row's type and nullable flag; anything else leaves the property as `any` with its `type` kept.
 * 3. A text `description`, an `enum` of strings (or numbers on a number type), string and number limits are read when they suit the type; otherwise they stay kept.
 * 4. An object reads its fields and `additionalProperties: false`; a list reads its `items` the same way (an items node that is not a schema object is unsupported).
 */
function readProperty(name: string, raw: Record<string, unknown>, required: boolean): FieldRow | string {
  const extra = bare(raw);
  let type: FieldType = 'any';
  let nullable = false;
  const rawType = raw['type'];
  if (typeof rawType === 'string' && FIELD_TYPES.includes(rawType as FieldType) && rawType !== 'any') {
    type = rawType as FieldType;
    delete extra['type'];
  } else if (Array.isArray(rawType) && rawType.length === 2 && rawType.includes('null')) {
    const other = rawType.find((t) => t !== 'null');
    if (typeof other === 'string' && FIELD_TYPES.includes(other as FieldType) && other !== 'any') {
      type = other as FieldType;
      nullable = true;
      delete extra['type'];
    }
  }
  let description = '';
  if (typeof raw['description'] === 'string') {
    description = raw['description'];
    delete extra['description'];
  }
  let enumValues: string[] | null = null;
  const rawEnum = raw['enum'];
  if (Array.isArray(rawEnum) && rawEnum.length > 0) {
    if (type === 'string' && rawEnum.every((v) => typeof v === 'string')) enumValues = rawEnum.map(String);
    else if ((type === 'number' || type === 'integer') && rawEnum.every(isNum)) enumValues = rawEnum.map(String);
    if (enumValues) delete extra['enum'];
  }
  let pattern = '';
  let minLength = '';
  let maxLength = '';
  if (type === 'string') {
    if (typeof raw['pattern'] === 'string') {
      pattern = raw['pattern'];
      delete extra['pattern'];
    }
    if (isNum(raw['minLength'])) {
      minLength = String(raw['minLength']);
      delete extra['minLength'];
    }
    if (isNum(raw['maxLength'])) {
      maxLength = String(raw['maxLength']);
      delete extra['maxLength'];
    }
  }
  let minimum = '';
  let maximum = '';
  if (type === 'number' || type === 'integer') {
    if (isNum(raw['minimum'])) {
      minimum = String(raw['minimum']);
      delete extra['minimum'];
    }
    if (isNum(raw['maximum'])) {
      maximum = String(raw['maximum']);
      delete extra['maximum'];
    }
  }
  let children: FieldRow[] = [];
  let closed = false;
  let requiredOrder: string[] = [];
  let orphanRequired: string[] = [];
  let itemType: ItemType = 'string';
  let hasItems = true;
  let itemMeta = EMPTY_META;
  let itemClosed = false;
  if (type === 'object') {
    const body = readBody(raw);
    if (typeof body === 'string') return body;
    children = body.rows;
    delete extra['properties'];
    if (body.requiredOk) {
      delete extra['required'];
      requiredOrder = body.requiredOrder;
      orphanRequired = body.orphan;
    }
    if (raw['additionalProperties'] === false) {
      closed = true;
      delete extra['additionalProperties'];
    }
  } else if (type === 'array') {
    const items = raw['items'];
    if (items === undefined) {
      hasItems = false;
      itemType = 'any';
    } else {
      if (!isObject(items)) return `list "${name}" has items that are not a schema object`;
      const read = readItems(items);
      if (typeof read === 'string') return read;
      ({ itemType, children, itemMeta, itemClosed } = read);
      delete extra['items'];
    }
  }
  return newRow({
    name,
    type,
    required,
    description,
    itemType,
    children,
    nullable,
    enumValues,
    pattern,
    minLength,
    maxLength,
    minimum,
    maximum,
    closed,
    hasItems,
    itemMeta,
    itemClosed,
    meta: { extra, keyOrder: Object.keys(raw), requiredOrder, orphanRequired },
  });
}

/** Reads the `items` node of a list: its type, and (for objects) its fields. */
function readItems(items: Record<string, unknown>): { itemType: ItemType; children: FieldRow[]; itemMeta: NodeMeta; itemClosed: boolean } | string {
  const extra = bare(items);
  const t = items['type'];
  let itemType: ItemType = 'any';
  if (typeof t === 'string' && ITEM_TYPES.includes(t as ItemType) && t !== 'any') {
    itemType = t as ItemType;
    delete extra['type'];
  }
  let children: FieldRow[] = [];
  let itemClosed = false;
  let requiredOrder: string[] = [];
  let orphanRequired: string[] = [];
  if (itemType === 'object') {
    const body = readBody(items);
    if (typeof body === 'string') return body;
    children = body.rows;
    delete extra['properties'];
    if (body.requiredOk) {
      delete extra['required'];
      requiredOrder = body.requiredOrder;
      orphanRequired = body.orphan;
    }
    if (items['additionalProperties'] === false) {
      itemClosed = true;
      delete extra['additionalProperties'];
    }
  }
  return { itemType, children, itemClosed, itemMeta: { extra, keyOrder: Object.keys(items), requiredOrder, orphanRequired } };
}

/**
 * Reads a schema text into form rows.
 * @param text The schema text; blank means no schema.
 * @returns `rows` (empty for blank text) with what is kept of the root, `invalid` when the text is not a JSON object, or `unsupported` with the first reason the list cannot show it.
 * @remarks Steps: parse; the root must be `type: object` (its `title`, `additionalProperties: false`, `$schema`, `$defs`, `anyOf` and the rest are kept); then read the properties as above.
 */
export function schemaToRows(text: string): FormModel {
  if (text.trim() === '') return { kind: 'rows', rows: [], root: EMPTY_ROOT };
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch (e) {
    return { kind: 'invalid', error: `Not valid JSON: ${e instanceof Error ? e.message : 'parse error'}.` };
  }
  if (!isObject(value)) return { kind: 'invalid', error: 'A schema must be a JSON object.' };
  if (value['type'] !== 'object') return { kind: 'unsupported', reason: 'the top level is not an object schema' };
  const body = readBody(value);
  if (typeof body === 'string') return { kind: 'unsupported', reason: body };
  const extra = bare(value);
  delete extra['type'];
  delete extra['properties'];
  if (body.requiredOk) delete extra['required'];
  let title = '';
  if (typeof value['title'] === 'string') {
    title = value['title'];
    delete extra['title'];
  }
  let closed = false;
  if (value['additionalProperties'] === false) {
    closed = true;
    delete extra['additionalProperties'];
  }
  return { kind: 'rows', rows: body.rows, root: { title, closed, meta: { extra, keyOrder: Object.keys(value), requiredOrder: body.requiredOrder, orphanRequired: body.orphan } } };
}

/**
 * Puts a node's keywords in order: its original order first, then anything new.
 * @param meta What is kept of the node.
 * @param modelled The keywords the rows edit (an undefined value is left out).
 * @returns The node with no prototype, ready for JSON.stringify.
 */
function ordered(meta: NodeMeta, modelled: Record<string, unknown>): Record<string, unknown> {
  const merged = bare({ ...meta.extra });
  for (const [k, v] of Object.entries(modelled)) if (v !== undefined) merged[k] = v;
  const out = Object.create(null) as Record<string, unknown>;
  for (const k of meta.keyOrder) if (k in merged && !(k in out)) out[k] = merged[k];
  for (const k of Object.keys(merged)) if (!(k in out)) out[k] = merged[k];
  return out;
}

/** The properties, required list and closed flag of a list of rows, for the node that owns them. */
function bodyOf(rows: readonly FieldRow[], meta: NodeMeta, closed: boolean): Record<string, unknown> {
  const properties = Object.create(null) as Record<string, unknown>;
  const requiredNames = new Set<string>();
  for (const row of rows) {
    const name = row.name.trim();
    if (name === '') continue;
    properties[name] = propertyOf(row);
    if (row.required) requiredNames.add(name);
  }
  const orphan = new Set(meta.orphanRequired);
  const required: string[] = [];
  for (const n of meta.requiredOrder) if ((orphan.has(n) || requiredNames.has(n)) && !required.includes(n)) required.push(n);
  for (const n of requiredNames) if (!required.includes(n)) required.push(n);
  const hasProperties = Object.keys(properties).length > 0 || meta.keyOrder.includes('properties') || meta.keyOrder.length === 0;
  return {
    properties: hasProperties ? properties : undefined,
    required: required.length > 0 || meta.keyOrder.includes('required') ? required : undefined,
    additionalProperties: closed ? false : undefined,
  };
}

/** Parses number text for a written limit; undefined when blank or not a number. */
function limit(text: string): number | undefined {
  const t = text.trim();
  if (t === '') return undefined;
  const n = Number(t);
  return Number.isFinite(n) ? n : undefined;
}

/** Builds the schema node of one row. */
function propertyOf(row: FieldRow): Record<string, unknown> {
  const numeric = row.type === 'number' || row.type === 'integer';
  const enumOut = row.enumValues && row.enumValues.length > 0 && (row.type === 'string' || numeric) ? row.enumValues.map((v) => (numeric && Number.isFinite(Number(v)) && v.trim() !== '' ? Number(v) : v)) : undefined;
  const modelled: Record<string, unknown> = {
    type: row.type === 'any' ? undefined : row.nullable ? [row.type, 'null'] : row.type,
    description: row.description.trim() !== '' ? row.description : undefined,
    enum: enumOut,
    pattern: row.type === 'string' && row.pattern !== '' ? row.pattern : undefined,
    minLength: row.type === 'string' ? limit(row.minLength) : undefined,
    maxLength: row.type === 'string' ? limit(row.maxLength) : undefined,
    minimum: numeric ? limit(row.minimum) : undefined,
    maximum: numeric ? limit(row.maximum) : undefined,
  };
  if (row.type === 'object') Object.assign(modelled, bodyOf(row.children, row.meta, row.closed));
  else if (row.type === 'array' && row.hasItems) {
    const itemBody = row.itemType === 'object' ? bodyOf(row.children, row.itemMeta, row.itemClosed) : {};
    modelled['items'] = ordered(row.itemMeta, { type: row.itemType === 'any' ? undefined : row.itemType, ...itemBody });
  }
  return ordered(row.meta, modelled);
}

/**
 * Builds the schema text for a list of rows.
 * @param rows The rows.
 * @param root What was kept of the root when the schema was read (its title, closed flag and untouched keywords); omit for a schema made in the list.
 * @returns Pretty-printed JSON Schema, or empty text when no row has a name and nothing is kept at the root (no schema).
 */
export function rowsToSchemaText(rows: readonly FieldRow[], root: RootMeta = EMPTY_ROOT): string {
  const named = rows.some((r) => r.name.trim() !== '');
  const keptAtRoot = root.title !== '' || root.closed || Object.keys(root.meta.extra).length > 0 || root.meta.keyOrder.includes('properties') || root.meta.keyOrder.includes('type');
  if (!named && !keptAtRoot) return '';
  const body = bodyOf(rows, root.meta, root.closed);
  const node = ordered(root.meta, { type: 'object', title: root.title !== '' ? root.title : undefined, ...body });
  return JSON.stringify(node, null, 2);
}

/** A short list of the rules a row carries, for a one-line summary (allowed values, pattern, lengths, limits, null, closed, kept keywords). */
export function ruleLabels(row: FieldRow): string[] {
  const labels: string[] = [];
  if (row.nullable) labels.push('may be empty (null)');
  if (row.enumValues && row.enumValues.length > 0) labels.push('allowed values');
  if (row.pattern !== '') labels.push('pattern');
  if (row.minLength !== '' || row.maxLength !== '') labels.push('length');
  if (row.minimum !== '' || row.maximum !== '') labels.push('range');
  if (row.type === 'object' && row.closed) labels.push('no other fields');
  return labels;
}

/** The names of the keywords kept on a row as written (for example `format` or `minItems`), which the list does not edit. */
export function keptKeywords(row: FieldRow): string[] {
  const own = Object.keys(row.meta.extra);
  const items = row.type === 'array' ? Object.keys(row.itemMeta.extra).map((k) => `items.${k}`) : [];
  return [...own, ...items];
}

/**
 * Finds problems in the rows the schema text cannot show.
 * @param rows The rows.
 * @returns A sentence for each repeated or blank-but-configured name, reserved name, or limit that is not a number; empty when fine.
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
      const numbers: [string, string][] = [
        ['shortest length', r.type === 'string' ? r.minLength : ''],
        ['longest length', r.type === 'string' ? r.maxLength : ''],
        ['smallest value', r.type === 'number' || r.type === 'integer' ? r.minimum : ''],
        ['largest value', r.type === 'number' || r.type === 'integer' ? r.maximum : ''],
      ];
      for (const [label, text] of numbers) if (text.trim() !== '' && limit(text) === undefined) problems.push(`${where}"${name}": the ${label} must be a number.`);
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
