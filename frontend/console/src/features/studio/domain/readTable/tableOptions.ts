/**
 * File: tableOptions.ts
 * Added 2026-11-27 (build-tabular-file-reading, T4). Pure helpers for the Read table step's text-valued options, shared by the node
 * type's validation and by the step editor: the column-types text form (`name = type`, one per line) and its table rows, the
 * columns-to-keep text form (one name per line), the type labels the editor shows, and the option value rules.
 * The stored values stay exactly in the server descriptor's forms; nothing here changes what is saved.
 */

/** The column types the server accepts, in the order the editor offers them. */
export const TABLE_COLUMN_TYPES = ['text', 'number', 'integer', 'boolean', 'date', 'datetime'] as const;

/** One column type the server accepts. */
export type TableColumnType = (typeof TABLE_COLUMN_TYPES)[number];

/** The plain label the editor shows for each stored column type. */
export const TABLE_TYPE_LABELS: Readonly<Record<TableColumnType, string>> = {
  text: 'Text',
  number: 'Number',
  integer: 'Whole number',
  boolean: 'Yes/No',
  date: 'Date',
  datetime: 'Date and time',
};

/** The most lines ColumnTypes or Columns may hold (the server's cap). */
export const TABLE_MAX_LINES = 200;

/** One row of the column-types table: a column name and the stored type text ('' while not chosen yet). */
export interface ColumnTypeRow {
  readonly name: string;
  readonly type: string;
}

/**
 * Turns the stored ColumnTypes text into table rows.
 * @param text The stored text, one `name = type` per line.
 * @returns One row per non-blank line; a line with no `=` becomes a row with that name and no type, so nothing typed is lost.
 * @remarks Steps: split on line breaks, skip blank lines, split each at its LAST `=` (a header may contain an equals sign), trim both sides.
 */
export function parseColumnTypes(text: string): ColumnTypeRow[] {
  const rows: ColumnTypeRow[] = [];
  for (const raw of text.split(/\r?\n/)) {
    if (raw.trim() === '') continue;
    const at = raw.lastIndexOf('=');
    rows.push(at < 0 ? { name: raw.trim(), type: '' } : { name: raw.slice(0, at).trim(), type: raw.slice(at + 1).trim() });
  }
  return rows;
}

/**
 * Turns table rows back into the stored ColumnTypes text.
 * @param rows The table rows.
 * @returns `name = type` lines joined by a line feed; a row with no name is left out, a row with no type is kept as the bare name so the editor can show its error.
 */
export function formatColumnTypes(rows: readonly ColumnTypeRow[]): string {
  return rows
    .filter((r) => r.name.trim() !== '')
    .map((r) => (r.type === '' ? r.name.trim() : `${r.name.trim()} = ${r.type}`))
    .join('\n');
}

/**
 * Turns the stored Columns text into a list of names.
 * @param text One name per line.
 * @returns The trimmed non-blank lines, in order.
 */
export function parseColumnList(text: string): string[] {
  return text
    .split(/\r?\n/)
    .map((l) => l.trim())
    .filter((l) => l !== '');
}

/**
 * Turns a list of names into the stored Columns text.
 * @param names The names to keep, in order.
 * @returns One name per line.
 */
export function formatColumnList(names: readonly string[]): string {
  return names
    .map((n) => n.trim())
    .filter((n) => n !== '')
    .join('\n');
}

/**
 * Finds the problems in a ColumnTypes text.
 * @param text The stored text.
 * @returns One plain sentence per problem: a line without a valid type, or more than 200 lines.
 */
export function columnTypeProblems(text: string): string[] {
  const rows = parseColumnTypes(text);
  const problems: string[] = [];
  for (const r of rows) {
    if (!(TABLE_COLUMN_TYPES as readonly string[]).includes(r.type)) problems.push(`Column type: choose a type for '${r.name}'.`);
  }
  if (rows.length > TABLE_MAX_LINES) problems.push(`Column types: at most ${TABLE_MAX_LINES} columns.`);
  return problems;
}

/** The only characters a date format may use (the server's rule). */
const DATE_FORMAT_CHARS = /^[dMyHhmsTf/\-.: ]*$/;

/**
 * Checks a Date format value.
 * @param value The text.
 * @returns A plain sentence when it is too long or uses a character other than d, M, y, H, h, m, s, f, T and / - . : and spaces; otherwise null.
 */
export function dateFormatProblem(value: string): string | null {
  if (value === '') return null;
  if (value.length > 40 || !DATE_FORMAT_CHARS.test(value)) return 'Date format may use only d, M, y, H, h, m, s, f, T and / - . : and spaces.';
  return null;
}

/**
 * Checks the Header row value.
 * @param value The stored text; empty means the default (1).
 * @returns A plain sentence when it is not a whole number from 0 to 100, otherwise null.
 */
export function headerRowProblem(value: string): string | null {
  const v = value.trim();
  if (v === '') return null;
  return /^\d+$/.test(v) && Number(v) <= 100 ? null : 'Header row must be a whole number from 0 to 100.';
}

/**
 * Checks the Max rows value.
 * @param value The stored text; empty means the default (500).
 * @returns A plain sentence when it is not a whole number from 1 to 500, otherwise null.
 */
export function maxRowsProblem(value: string): string | null {
  const v = value.trim();
  if (v === '') return null;
  return /^\d+$/.test(v) && Number(v) >= 1 && Number(v) <= 500 ? null : 'Max rows must be a whole number from 1 to 500.';
}
