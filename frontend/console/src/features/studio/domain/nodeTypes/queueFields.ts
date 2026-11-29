// File: queueFields.ts
// Pure helpers for the work queue steps' list properties (build-queue-dispatch): the "Fields" list (name and value rows that become a JSON mapping, used by
// Add to work queue Content and the End step's Result) and the "Reporting fields" list (name, value and a type, serialised to the JSON list
// [{"name","value","type"}] the Agent Runner reads). The rules mirror the server's: at most 30 reporting fields, names of letters, digits and
// underscore, a type of text, number, date or boolean. Nothing here touches the DOM, so the editors and the node validators share one source of truth.

/** The most reporting fields one step may declare (the server's cap). */
export const MAX_REPORTING_FIELDS = 30;

/** The most rows a bulk add may take (the server's cap, also the per-run limit). */
export const MAX_BULK_ROWS = 500;

/** Reporting field and mapping field names: letters, digits and underscores only. */
export const FIELD_NAME_PATTERN = /^[A-Za-z0-9_]+$/;

/** The longest name the server accepts. */
export const MAX_FIELD_NAME_LENGTH = 64;

/** The four reporting field types, as the server names them. */
export type ReportingFieldType = 'text' | 'number' | 'date' | 'boolean';

/** The types with the labels the editor shows. */
export const REPORTING_FIELD_TYPES: readonly { readonly value: ReportingFieldType; readonly label: string }[] = [
  { value: 'text', label: 'Text' },
  { value: 'number', label: 'Number' },
  { value: 'date', label: 'Date' },
  { value: 'boolean', label: 'Yes/No' },
];

/** One name and value row of a fields mapping. */
export interface FieldRow {
  readonly name: string;
  readonly value: string;
}

/** One reporting field row. */
export interface ReportingFieldRow extends FieldRow {
  readonly type: ReportingFieldType;
}

/** The result of reading a stored mapping as rows: the rows, or why the text cannot be shown as rows. */
export type FieldRowsRead = { readonly ok: true; readonly rows: FieldRow[] } | { readonly ok: false; readonly error: string };

/**
 * Reads a JSON mapping text as name and value rows.
 * @param text The stored property text (empty means no rows).
 * @returns The rows in the text's order, or `ok: false` when the text is not a JSON object whose values are all text (then only the JSON view can show it).
 * @remarks Steps: treat blank text as no rows; parse the JSON; require an object; require every value to be a string; map each member to a row.
 */
export function readFieldRows(text: string): FieldRowsRead {
  if (text.trim() === '') return { ok: true, rows: [] };
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return { ok: false, error: 'This is not valid JSON.' };
  }
  if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) return { ok: false, error: 'The fields must be a set of named values.' };
  const rows: FieldRow[] = [];
  for (const [name, value] of Object.entries(parsed as Record<string, unknown>)) {
    if (typeof value !== 'string') return { ok: false, error: `The value of "${name}" is not text, so it can only be edited as JSON.` };
    rows.push({ name, value });
  }
  return { ok: true, rows };
}

/**
 * Writes rows as the JSON mapping text the step stores.
 * @param rows The rows; a row with a blank name is left out, and a repeated name keeps its last value.
 * @returns A compact JSON object text, or an empty string when no row has a name.
 * @remarks Steps: drop rows without a name; build an object in row order; serialise it.
 */
export function writeFieldRows(rows: readonly FieldRow[]): string {
  const named = rows.filter((r) => r.name.trim() !== '');
  if (named.length === 0) return '';
  const out: Record<string, string> = {};
  for (const r of named) out[r.name.trim()] = r.value;
  return JSON.stringify(out);
}

/** The result of reading a stored reporting fields list. */
export type ReportingFieldsRead = { readonly ok: true; readonly rows: ReportingFieldRow[] } | { readonly ok: false; readonly error: string };

/**
 * Reads the stored reporting fields text as rows.
 * @param text The stored JSON list text (empty means none).
 * @returns The rows, or `ok: false` with a reason when the text is not a list of `{name, value, type}`.
 * @remarks Steps: blank is an empty list; parse; require an array of objects; take name and value as text (a non-text value fails), and the type as one of the four (a missing type is text).
 */
export function readReportingFields(text: string): ReportingFieldsRead {
  if (text.trim() === '') return { ok: true, rows: [] };
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return { ok: false, error: 'This is not valid JSON.' };
  }
  if (!Array.isArray(parsed)) return { ok: false, error: 'The reporting fields must be a list.' };
  const rows: ReportingFieldRow[] = [];
  for (const entry of parsed) {
    if (entry === null || typeof entry !== 'object' || Array.isArray(entry)) return { ok: false, error: 'Each reporting field must have a name, a value and a type.' };
    const { name, value, type } = entry as Record<string, unknown>;
    if (typeof name !== 'string' || (value !== undefined && typeof value !== 'string')) return { ok: false, error: 'Each reporting field must have a text name and a text value.' };
    const kind = type === undefined ? 'text' : REPORTING_FIELD_TYPES.find((t) => t.value === type)?.value;
    if (!kind) return { ok: false, error: `The type of "${name}" must be text, number, date or boolean.` };
    rows.push({ name, value: value ?? '', type: kind });
  }
  return { ok: true, rows };
}

/**
 * Writes reporting field rows as the JSON list text the step stores.
 * @param rows The rows; a row with a blank name is left out.
 * @returns A compact JSON list, or an empty string when no row has a name.
 */
export function writeReportingFields(rows: readonly ReportingFieldRow[]): string {
  const named = rows.filter((r) => r.name.trim() !== '');
  if (named.length === 0) return '';
  return JSON.stringify(named.map((r) => ({ name: r.name.trim(), value: r.value, type: r.type })));
}

/**
 * Checks a list of field names against the shared rules.
 * @param names The names, in order (blank names are ignored: they are not saved).
 * @returns Sentences for the problems found; empty when the names are fine.
 * @remarks Steps: a name that is not letters, digits or underscore (or longer than 64) is one problem; a name used twice (ignoring case) is another.
 */
export function fieldNameProblems(names: readonly string[]): string[] {
  const problems: string[] = [];
  const seen = new Set<string>();
  let badName = false;
  let duplicate = false;
  for (const raw of names) {
    const name = raw.trim();
    if (name === '') continue;
    if (!FIELD_NAME_PATTERN.test(name) || name.length > MAX_FIELD_NAME_LENGTH) badName = true;
    const key = name.toLowerCase();
    if (seen.has(key)) duplicate = true;
    seen.add(key);
  }
  if (badName) problems.push('Field names may contain letters, numbers and underscores.');
  if (duplicate) problems.push('Each field name can be used only once.');
  return problems;
}

/**
 * Checks reporting field rows against the server's rules.
 * @param rows The rows.
 * @returns Sentences for the problems found; empty when the list is fine.
 * @remarks Steps: more than 30 named rows is one problem; then the name rules; a named row with no value is one problem.
 */
export function reportingFieldProblems(rows: readonly ReportingFieldRow[]): string[] {
  const named = rows.filter((r) => r.name.trim() !== '');
  const problems: string[] = [];
  if (named.length > MAX_REPORTING_FIELDS) problems.push(`Add at most ${MAX_REPORTING_FIELDS} reporting fields.`);
  problems.push(...fieldNameProblems(named.map((r) => r.name)));
  if (named.some((r) => r.value.trim() === '')) problems.push('Give every reporting field a value.');
  return problems;
}

/**
 * Checks a fields mapping text (Content or Result) for the problems the editor reports under the list.
 * @param text The stored property text.
 * @param requireOne True when at least one field is required (Add to work queue content).
 * @returns Sentences for the problems found; empty when fine. A text the rows cannot show is checked for JSON validity only.
 */
export function fieldsMappingProblems(text: string, requireOne: boolean): string[] {
  if (text.trim() === '') return requireOne ? ['Add at least one field.'] : [];
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return ['The fields must be valid JSON.'];
  }
  if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) return ['The fields must be a set of named values.'];
  const names = Object.keys(parsed as Record<string, unknown>);
  if (requireOne && names.length === 0) return ['Add at least one field.'];
  return fieldNameProblems(names);
}
