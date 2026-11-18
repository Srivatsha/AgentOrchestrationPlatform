// File: toolArguments.ts
// Reads and edits the "Arguments" text of a tool.run node: one `name = value` per line, the same syntax as
// transform.set's Fields (it reuses parseTransformFields, which mirrors the Agent Runner's parser), at most 50 lines.
// The Studio editor generates one field per input of the pinned tool version and writes each back into these
// lines, so the stored text is exactly what the server evaluates. Also derives the generated fields from a tool's
// input schema, leaving out any parameter the tool fixes (those cannot be set by a step).

import { MAX_TRANSFORM_FIELDS, parseTransformFields } from './transformFields';

/** Mirrors NodeBindings.MaxToolArguments. */
export const MAX_TOOL_ARGUMENTS = MAX_TRANSFORM_FIELDS;

/** One input of a tool, as a form field. */
export interface ToolArgumentField {
  readonly name: string;
  readonly kind: 'string' | 'number' | 'boolean' | 'enum';
  readonly required: boolean;
  readonly description: string;
  readonly enumValues: readonly string[];
}

/** The generated fields plus the schema properties the form cannot render. */
export interface ToolArgumentFields {
  readonly fields: readonly ToolArgumentField[];
  /** Names of properties of an unsupported type (object, array, none); the raw lines text can still set them. */
  readonly unsupported: readonly string[];
  /** Every input name the schema declares (supported or not, fixed ones excluded): the names a line may use. */
  readonly declared: readonly string[];
}

/**
 * Generates the argument fields of a tool version from its input schema.
 * @param inputSchemaJson The tool version's input schema text.
 * @param fixedParametersJson The tool version's fixed parameters (JSON object text), or null/undefined.
 * @returns Fields for string, number, integer, boolean and string-enum properties; unsupported names listed apart; a parameter the tool fixes is in neither list.
 * @remarks Steps: parse the schema (anything unparseable gives no fields); read `properties` and `required`; drop names that appear in the fixed parameters; map each remaining property by its type.
 */
export function toolArgumentFieldsOf(inputSchemaJson: string, fixedParametersJson?: string | null): ToolArgumentFields {
  const empty: ToolArgumentFields = { fields: [], unsupported: [], declared: [] };
  let schema: { properties?: unknown; required?: unknown };
  try {
    const parsed: unknown = JSON.parse(inputSchemaJson);
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return empty;
    schema = parsed as typeof schema;
  } catch {
    return empty;
  }
  const props = schema.properties;
  if (typeof props !== 'object' || props === null || Array.isArray(props)) return empty;
  const required = Array.isArray(schema.required) ? (schema.required as unknown[]).filter((k): k is string => typeof k === 'string') : [];
  const fixed = new Set(fixedNamesOf(fixedParametersJson));
  const fields: ToolArgumentField[] = [];
  const unsupported: string[] = [];
  const declared: string[] = [];
  for (const [name, raw] of Object.entries(props as Record<string, unknown>)) {
    if (fixed.has(name)) continue;
    declared.push(name);
    const p = (typeof raw === 'object' && raw !== null ? raw : {}) as { type?: unknown; enum?: unknown; description?: unknown };
    const base = { name, required: required.includes(name), description: typeof p.description === 'string' ? p.description : '' };
    if (Array.isArray(p.enum) && p.enum.length > 0 && p.enum.every((v) => typeof v === 'string')) fields.push({ ...base, kind: 'enum', enumValues: p.enum as string[] });
    else if (p.type === 'string') fields.push({ ...base, kind: 'string', enumValues: [] });
    else if (p.type === 'number' || p.type === 'integer') fields.push({ ...base, kind: 'number', enumValues: [] });
    else if (p.type === 'boolean') fields.push({ ...base, kind: 'boolean', enumValues: [] });
    else unsupported.push(name);
  }
  return { fields, unsupported, declared };
}

/**
 * Lists the parameter names a tool version fixes.
 * @param fixedParametersJson JSON object text, or null/undefined.
 * @returns The member names; empty when absent or not an object.
 */
export function fixedNamesOf(fixedParametersJson?: string | null): string[] {
  if (!fixedParametersJson) return [];
  try {
    const parsed: unknown = JSON.parse(fixedParametersJson);
    return typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed) ? Object.keys(parsed) : [];
  } catch {
    return [];
  }
}

/**
 * Reads the value written for one argument.
 * @param text The Arguments text.
 * @param name The argument name.
 * @returns The text after the `=` on the line for that name, or '' when there is none (or the text does not parse).
 */
export function getArgumentValue(text: string | undefined, name: string): string {
  const parsed = parseTransformFields(text);
  return parsed.fields.find((f) => f.name === name)?.expression ?? '';
}

/**
 * Sets one argument in the Arguments text.
 * @param text The current Arguments text.
 * @param name The argument name.
 * @param value The new value; an empty value removes the line. Line breaks are folded to spaces (a value is one line).
 * @returns The new text: the existing line for the name is replaced in place, a new line is appended, other lines (including comments) are untouched.
 * @remarks Steps: split into lines; find the line whose name (before the first `=`) matches; replace, remove or append; join with newlines.
 */
export function setArgumentValue(text: string | undefined, name: string, value: string): string {
  const clean = value.replace(/\r?\n/g, ' ').trim();
  const lines = (text ?? '').split('\n');
  const index = lines.findIndex((line) => {
    const t = line.trim();
    if (t === '' || t.startsWith('#')) return false;
    const eq = t.indexOf('=');
    return eq >= 0 && t.slice(0, eq).trim() === name;
  });
  if (index >= 0) {
    if (clean === '') lines.splice(index, 1);
    else lines[index] = `${name} = ${clean}`;
  } else if (clean !== '') {
    if (lines.length === 1 && lines[0].trim() === '') lines[0] = `${name} = ${clean}`;
    else lines.push(`${name} = ${clean}`);
  }
  return lines.join('\n');
}
