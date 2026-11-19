/**
 * File: manifestForm.ts
 * Added 2026-11-18 (build-connector-framework). Pure helpers behind the definition draft editor's form view. The
 * editor's single source of truth is the manifest TEXT (the JSON view edits it directly); the form view parses it,
 * changes one field and writes the text back, so the two views can never disagree. Only the commonly edited fields are
 * form fields (display, version, auth type, timeout, and each operation's key, name, category, description, method,
 * path and records path); everything else (parameters, paging, schemas) stays in the JSON view. There is no side
 * effect field: only Read operations exist, so the form cannot set one. No React and no I/O.
 */

/** A parsed manifest: a plain JSON object. */
export type Manifest = Record<string, unknown>;

/** The operation fields the form edits. */
export interface OperationFormValues {
  key: string;
  displayName: string;
  category: string;
  description: string;
  method: string;
  path: string;
  recordsPath: string;
}

/**
 * Parses manifest text.
 * @param text The manifest JSON text.
 * @returns The object, or null when the text is not a JSON object.
 */
export function parseManifestObject(text: string): Manifest | null {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Manifest) : null;
  } catch {
    return null;
  }
}

/**
 * Writes a manifest back as text.
 * @param manifest The manifest object.
 * @returns Two-space indented JSON.
 */
export function stringifyManifest(manifest: Manifest): string {
  return JSON.stringify(manifest, null, 2);
}

/** Reads a nested object, or an empty one. */
function objectAt(parent: Manifest, key: string): Manifest {
  const v = parent[key];
  return typeof v === 'object' && v !== null && !Array.isArray(v) ? (v as Manifest) : {};
}

/** Reads a string, or an empty one. */
function text(v: unknown): string {
  return typeof v === 'string' ? v : '';
}

/**
 * Reads the display block.
 * @param m The manifest.
 * @returns Name, description and icon key (empty when absent).
 */
export function readDisplay(m: Manifest): { name: string; description: string; iconKey: string } {
  const d = objectAt(m, 'display');
  return { name: text(d.name), description: text(d.description), iconKey: text(d.iconKey) };
}

/**
 * Changes the display block.
 * @param m The manifest.
 * @param patch The fields to set.
 * @returns A new manifest.
 */
export function updateDisplay(m: Manifest, patch: Partial<{ name: string; description: string; iconKey: string }>): Manifest {
  return { ...m, display: { ...objectAt(m, 'display'), ...patch } };
}

/**
 * Reads the operations as form values.
 * @param m The manifest.
 * @returns One entry per operation, in order.
 */
export function readOperations(m: Manifest): OperationFormValues[] {
  const list = Array.isArray(m.operations) ? (m.operations as unknown[]) : [];
  return list.map((o) => {
    const op = typeof o === 'object' && o !== null ? (o as Manifest) : {};
    const http = objectAt(op, 'http');
    return {
      key: text(op.key),
      displayName: text(op.displayName),
      category: text(op.category),
      description: text(op.description),
      method: text(http.method) || 'GET',
      path: text(http.path),
      recordsPath: text(http.recordsPath),
    };
  });
}

/**
 * Changes one operation.
 * @param m The manifest.
 * @param index The operation's position.
 * @param patch The form fields to set.
 * @returns A new manifest (unchanged when the index is out of range).
 */
export function updateOperation(m: Manifest, index: number, patch: Partial<OperationFormValues>): Manifest {
  const list = Array.isArray(m.operations) ? [...(m.operations as unknown[])] : [];
  if (index < 0 || index >= list.length) return m;
  const op = (typeof list[index] === 'object' && list[index] !== null ? list[index] : {}) as Manifest;
  const http = { ...objectAt(op, 'http') };
  const next: Manifest = { ...op };
  for (const [k, v] of Object.entries(patch)) {
    if (k === 'method' || k === 'path' || k === 'recordsPath') http[k] = v;
    else next[k] = v;
  }
  next.http = http;
  list[index] = next;
  return { ...m, operations: list };
}

/**
 * Appends a new GET operation with a unique key.
 * @param m The manifest.
 * @returns A new manifest.
 */
export function addOperation(m: Manifest): Manifest {
  const list = Array.isArray(m.operations) ? [...(m.operations as unknown[])] : [];
  const used = new Set(readOperations(m).map((o) => o.key));
  let n = list.length + 1;
  while (used.has(`operation_${n}`)) n += 1;
  list.push({ key: `operation_${n}`, displayName: `Operation ${n}`, category: 'General', description: '', http: { method: 'GET', path: '/', recordsPath: '' } });
  return { ...m, operations: list };
}

/**
 * Removes one operation.
 * @param m The manifest.
 * @param index The operation's position.
 * @returns A new manifest.
 */
export function removeOperation(m: Manifest, index: number): Manifest {
  const list = Array.isArray(m.operations) ? (m.operations as unknown[]).filter((_, i) => i !== index) : [];
  return { ...m, operations: list };
}

/**
 * Reads the connection parameter names a definition asks for.
 * @param manifestJson A version's manifest text.
 * @returns The properties of `connectionParameters` with their type, whether required, and description; empty when none.
 */
export function readConnectionParameters(manifestJson: string): { name: string; type: string; required: boolean; description: string }[] {
  const m = parseManifestObject(manifestJson);
  if (!m) return [];
  const schema = objectAt(m, 'connectionParameters');
  const props = objectAt(schema, 'properties');
  const required = Array.isArray(schema.required) ? (schema.required as unknown[]).filter((r): r is string => typeof r === 'string') : [];
  return Object.entries(props).map(([name, def]) => {
    const d = typeof def === 'object' && def !== null ? (def as Manifest) : {};
    return { name, type: text(d.type) || 'string', required: required.includes(name), description: text(d.description) };
  });
}

/**
 * Lists a version's operations as key and display name, for the tool editor's operation picker.
 * @param manifestJson A version's manifest text.
 * @returns One entry per operation.
 */
export function readOperationChoices(manifestJson: string): { key: string; displayName: string; description: string }[] {
  const m = parseManifestObject(manifestJson);
  return m ? readOperations(m).map((o) => ({ key: o.key, displayName: o.displayName || o.key, description: o.description })) : [];
}

/** One parameter an operation declares (for the tool editor's fixed-parameter picker). */
export interface OperationParameter {
  name: string;
  /** string, integer, number or boolean (a missing or unknown type reads as string). */
  type: string;
  required: boolean;
  description: string;
  /** The allowed values as text; empty when the parameter has no enum. */
  enumValues: string[];
}

/**
 * Lists the parameter names that carry the connector's credential on the wire.
 * @param manifestJson A version's manifest text.
 * @returns The apiKey header or query name from the auth placement (when there is one), plus Authorization for basic and bearer; empty otherwise or when unreadable.
 * @remarks Steps: parse; read auth.type and auth.placement.name; apiKey contributes its placement name; basic and bearer contribute Authorization.
 */
export function readCredentialParameterNames(manifestJson: string): string[] {
  const m = parseManifestObject(manifestJson);
  const auth = m && typeof m.auth === 'object' && m.auth !== null ? (m.auth as Manifest) : null;
  if (!auth) return [];
  const type = text(auth.type);
  const names: string[] = [];
  const placement = typeof auth.placement === 'object' && auth.placement !== null ? (auth.placement as Manifest) : null;
  if (type === 'apiKey' && placement && text(placement.name) !== '') names.push(text(placement.name));
  if (type === 'basic' || type === 'bearer') names.push('Authorization');
  return names;
}

/**
 * Lists the parameters one operation of a manifest declares.
 * @param manifestJson A version's manifest text.
 * @param operationKey The operation key.
 * @returns The declared parameters in manifest order; empty when the operation or its parameters are missing.
 * @remarks Steps: parse; find the operation by key; keep entries that have a string name; read type, required, description and the enum as text.
 */
export function readOperationParameters(manifestJson: string, operationKey: string): OperationParameter[] {
  const m = parseManifestObject(manifestJson);
  if (!m || !Array.isArray(m.operations)) return [];
  const op = (m.operations as unknown[]).find((o) => typeof o === 'object' && o !== null && text((o as Manifest).key) === operationKey) as Manifest | undefined;
  if (!op || !Array.isArray(op.parameters)) return [];
  const out: OperationParameter[] = [];
  for (const p of op.parameters as unknown[]) {
    if (typeof p !== 'object' || p === null) continue;
    const d = p as Manifest;
    const name = text(d.name);
    if (name === '') continue;
    out.push({
      name,
      type: ['integer', 'number', 'boolean'].includes(text(d.type)) ? text(d.type) : 'string',
      required: d.required === true,
      description: text(d.description),
      enumValues: Array.isArray(d.enum) ? (d.enum as unknown[]).map((v) => String(v)) : [],
    });
  }
  return out;
}
