// File: schemaPaths.ts
// Pure helpers that turn a JSON Schema (as text or parsed) into the things Studio needs for typed bindings
// (build-agent-contracts, ADR 0002): the list of pickable paths under an object schema, the type at a given binding
// path, and whether a source type fits a target type. No React and no I/O.
//
// KEYWORD SUBSET (the one the platform's server-side validator enforces): type, properties, items, required, enum,
// local $ref / $defs (and "definitions"), and allOf / anyOf / oneOf handled SHALLOWLY:
//   * allOf merges the properties and required lists of its branches into one object;
//   * anyOf / oneOf: when every branch has the same type, that is the type (object branches contribute their
//     properties, none of them required); otherwise the type is UNKNOWN.
// Anything else (patternProperties, if/then, additionalProperties other than a flag) is ignored: a type Studio cannot
// say is UNKNOWN, and an unknown type is always accepted, so Studio never warns about something that would run.
// The server's promotion check (AGENT_INPUT_MISMATCH) is the authority; these helpers move the common mistakes earlier.

import type { PathStep } from './bindingSyntax';

/** A parsed JSON Schema node (an arbitrary object). */
export type SchemaNode = Readonly<Record<string, unknown>>;

/** The JSON types Studio distinguishes. `undefined` anywhere means "unknown". */
export type SchemaType = 'string' | 'number' | 'integer' | 'boolean' | 'object' | 'array' | 'null';

/** One pickable path under an object schema. */
export interface SchemaPath {
  /** The path text relative to the schema root, e.g. `vendor`, `lines[0].amount`. */
  readonly path: string;
  /** The type at that path, or undefined when the schema does not say. */
  readonly type: SchemaType | undefined;
  /** True when every object on the way to it lists it as required. */
  readonly required: boolean;
  /** The allowed values when the schema declares an enum. */
  readonly enumValues?: readonly unknown[];
}

/** Most paths one schema offers, so a huge schema cannot flood the picker. */
export const MAX_SCHEMA_PATHS = 200;
/** Deepest nesting of properties and array items followed. */
export const MAX_SCHEMA_DEPTH = 5;
/** Deepest chain of $ref followed (guards a self-referencing schema). */
const MAX_REF_DEPTH = 8;

const TYPES: readonly string[] = ['string', 'number', 'integer', 'boolean', 'object', 'array', 'null'];

/** True when a value is a plain (non-array) object. */
function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/**
 * Parses JSON Schema text.
 * @param text The schema text; blank means "no schema".
 * @returns `{ ok: true, schema: null }` for blank text, `{ ok: true, schema }` for an object, or an error sentence for text that is not a JSON object.
 */
export function parseSchemaText(text: string | null | undefined): { ok: true; schema: SchemaNode | null } | { ok: false; error: string } {
  if (text === null || text === undefined || text.trim() === '') return { ok: true, schema: null };
  try {
    const value: unknown = JSON.parse(text);
    if (!isObject(value)) return { ok: false, error: 'A schema must be a JSON object.' };
    return { ok: true, schema: value };
  } catch (e) {
    return { ok: false, error: `Not valid JSON: ${e instanceof Error ? e.message : 'parse error'}.` };
  }
}

/**
 * Follows a local `$ref` ("#/$defs/name" or "#/definitions/name") to its target.
 * @param root The schema root the ref is relative to.
 * @param node The node that may carry a `$ref`.
 * @returns The target node (refs followed up to a fixed depth), the node itself when it has no ref, or undefined when a ref cannot be resolved.
 */
export function resolveRef(root: SchemaNode, node: SchemaNode): SchemaNode | undefined {
  let current: SchemaNode = node;
  for (let depth = 0; depth < MAX_REF_DEPTH; depth++) {
    const ref = current['$ref'];
    if (typeof ref !== 'string') return current;
    const match = /^#\/(\$defs|definitions)\/([^/]+)$/.exec(ref);
    if (!match) return undefined;
    const defs = root[match[1]];
    const defName = decodeURIComponent(match[2]);
    const target = isObject(defs) && Object.prototype.hasOwnProperty.call(defs, defName) ? defs[defName] : undefined;
    if (!isObject(target)) return undefined;
    current = target;
  }
  return undefined;
}

/**
 * Reads the effective type of a schema node.
 * @param root The schema root (for refs).
 * @param node The node.
 * @returns The type, or undefined when it is not stated or cannot be settled.
 * @remarks
 * Steps:
 * 1. Follow a `$ref`.
 * 2. Read `type` (the first non-null entry of a type list).
 * 3. With no type, infer object from `properties`, array from `items`, and the type of an enum's values.
 * 4. With still nothing, look at allOf (first branch that says) and anyOf / oneOf (all branches must agree).
 */
export function typeOf(root: SchemaNode, node: SchemaNode, depth = 0): SchemaType | undefined {
  const n = resolveRef(root, node);
  if (!n || depth > MAX_REF_DEPTH) return undefined;
  const declared = n['type'];
  const list = Array.isArray(declared) ? declared : [declared];
  const first = list.find((t) => typeof t === 'string' && t !== 'null' && TYPES.includes(t));
  if (typeof first === 'string') return first as SchemaType;
  if (list.includes('null') && list.length === 1) return 'null';
  if (isObject(n['properties'])) return 'object';
  if (isObject(n['items'])) return 'array';
  if (Array.isArray(n['enum']) && n['enum'].length > 0) {
    const kinds = new Set(n['enum'].map((v) => (typeof v === 'number' ? (Number.isInteger(v) ? 'integer' : 'number') : typeof v === 'string' ? 'string' : typeof v === 'boolean' ? 'boolean' : 'other')));
    if (kinds.size === 1) {
      const only = [...kinds][0];
      if (only !== 'other') return only as SchemaType;
    }
  }
  if (Array.isArray(n['allOf'])) {
    for (const branch of n['allOf']) {
      const t = isObject(branch) ? typeOf(root, branch, depth + 1) : undefined;
      if (t) return t;
    }
  }
  for (const key of ['anyOf', 'oneOf'] as const) {
    const branches = n[key];
    if (Array.isArray(branches) && branches.length > 0) {
      const kinds = branches.map((b) => (isObject(b) ? typeOf(root, b, depth + 1) : undefined));
      if (kinds.every((k) => k !== undefined && k === kinds[0])) return kinds[0];
    }
  }
  return undefined;
}

/** An object schema's merged view: its properties and which are required. */
interface ObjectView {
  readonly properties: Map<string, SchemaNode>;
  readonly required: Set<string>;
}

/**
 * Merges the properties of an object schema node, following refs and (shallowly) allOf / anyOf / oneOf.
 * @param root The schema root.
 * @param node The node.
 * @returns The merged properties, or null when the node has none to offer.
 * @remarks Steps: take the node's own properties and required list; merge each allOf branch the same way (required unions); merge each anyOf / oneOf object branch's properties as NOT required.
 */
export function objectViewOf(root: SchemaNode, node: SchemaNode, depth = 0): ObjectView | null {
  const n = resolveRef(root, node);
  if (!n || depth > MAX_REF_DEPTH) return null;
  const view: ObjectView = { properties: new Map(), required: new Set() };
  const props = n['properties'];
  if (isObject(props)) for (const [k, v] of Object.entries(props)) if (isObject(v)) view.properties.set(k, v);
  if (Array.isArray(n['required'])) for (const r of n['required']) if (typeof r === 'string') view.required.add(r);
  if (Array.isArray(n['allOf'])) {
    for (const branch of n['allOf']) {
      const sub = isObject(branch) ? objectViewOf(root, branch, depth + 1) : null;
      if (!sub) continue;
      for (const [k, v] of sub.properties) if (!view.properties.has(k)) view.properties.set(k, v);
      for (const r of sub.required) view.required.add(r);
    }
  }
  for (const key of ['anyOf', 'oneOf'] as const) {
    const branches = n[key];
    if (!Array.isArray(branches)) continue;
    for (const branch of branches) {
      const sub = isObject(branch) ? objectViewOf(root, branch, depth + 1) : null;
      if (!sub) continue;
      for (const [k, v] of sub.properties) if (!view.properties.has(k)) view.properties.set(k, v);
    }
  }
  return view.properties.size > 0 || view.required.size > 0 ? view : null;
}

/** The enum values of a node (after refs), or undefined. */
function enumOf(root: SchemaNode, node: SchemaNode): readonly unknown[] | undefined {
  const n = resolveRef(root, node);
  return n && Array.isArray(n['enum']) ? (n['enum'] as unknown[]) : undefined;
}

/** The schema of an array node's items, or undefined. */
function itemsOf(root: SchemaNode, node: SchemaNode): SchemaNode | undefined {
  const n = resolveRef(root, node);
  const items = n?.['items'];
  return isObject(items) ? items : undefined;
}

/**
 * Lists every path a binding can pick under a schema.
 * @param root The schema root (its top level is normally an object).
 * @param options `prefix` is put before every path (for example `result`); `max` caps the number of paths.
 * @returns Paths in document order. An object contributes itself and its properties; an array contributes itself and, one `[0]` deep, its items (and their properties when the items are objects).
 * @remarks
 * Steps:
 * 1. Walk the object view of the node: for each property emit a path with its type, required flag and enum.
 * 2. Recurse into object properties and into array items (as `name[0]`), up to MAX_SCHEMA_DEPTH levels and `max` paths in all.
 * 3. A property that is required only counts as required when every parent on the way is required too.
 */
export function listSchemaPaths(root: SchemaNode, options: { prefix?: string; max?: number } = {}): SchemaPath[] {
  const max = options.max ?? MAX_SCHEMA_PATHS;
  const out: SchemaPath[] = [];

  /** Walks one object node, appending paths under `base`. */
  const walk = (node: SchemaNode, base: string, parentRequired: boolean, depth: number): void => {
    if (depth > MAX_SCHEMA_DEPTH) return;
    const view = objectViewOf(root, node);
    if (!view) return;
    for (const [name, child] of view.properties) {
      if (out.length >= max) return;
      const path = base === '' ? name : `${base}.${name}`;
      const required = parentRequired && view.required.has(name);
      const type = typeOf(root, child);
      const enumValues = enumOf(root, child);
      out.push({ path, type, required, ...(enumValues ? { enumValues } : {}) });
      if (type === 'object') walk(child, path, required, depth + 1);
      if (type === 'array') {
        const items = itemsOf(root, child);
        if (items) {
          const itemPath = `${path}[0]`;
          const itemType = typeOf(root, items);
          if (itemType && itemType !== 'object' && out.length < max) out.push({ path: itemPath, type: itemType, required: false });
          if (itemType === 'object') walk(items, itemPath, false, depth + 1);
        }
      }
    }
  };

  walk(root, options.prefix ?? '', true, 1);
  return out;
}

/**
 * Finds the type at a binding path below a schema.
 * @param root The schema root.
 * @param steps The path steps (names and indexes) below the root.
 * @returns The type there, or undefined when it is unknown (the path leaves what the schema describes, or the schema does not say).
 * @remarks Steps: for a name step take the object view's property of that name; for an index step take the array's items; stop with undefined the moment a step cannot be followed.
 */
export function typeAtPath(root: SchemaNode, steps: readonly PathStep[]): SchemaType | undefined {
  let node: SchemaNode | undefined = root;
  for (const step of steps) {
    if (!node) return undefined;
    if ('name' in step) {
      const view = objectViewOf(root, node);
      node = view?.properties.get(step.name);
    } else {
      node = typeOf(root, node) === 'array' ? itemsOf(root, node) : undefined;
    }
  }
  return node ? typeOf(root, node) : undefined;
}

/**
 * Says whether a value of one type can be bound where another is expected.
 * @param source The type of the bound value, or undefined when unknown.
 * @param target The type the receiving property declares, or undefined when unknown.
 * @returns True when either is unknown or they are compatible; integer and number fit each other.
 */
export function typesCompatible(source: SchemaType | undefined, target: SchemaType | undefined): boolean {
  if (!source || !target) return true;
  if (source === target) return true;
  return (source === 'integer' || source === 'number') && (target === 'integer' || target === 'number');
}
