/**
 * File: previewOptions.ts
 * Added 2026-11-27 (build-tabular-file-reading, T4). Builds the `options` part of a table preview request from a Read table
 * node's properties, and words the hint that goes with a file problem. The option names are the step's own property names, the
 * values are strings, numbers or booleans, and an option the author left empty is left out so the server's default applies.
 * The file itself and the ArtifactId binding are never part of the options.
 */
import type { TablePreviewOptions } from '@/shared/api/ITablePreviewClient';

/** The step properties the preview route accepts as options (the file binding is not one of them). */
export const TABLE_PREVIEW_OPTION_KEYS = [
  'Format',
  'Sheet',
  'HeaderRow',
  'Delimiter',
  'Encoding',
  'ColumnTypes',
  'DecimalSeparator',
  'DateFormat',
  'Columns',
  'MaxRows',
  'IfMoreRows',
  'OnBadRow',
  'SkipEmptyRows',
] as const;

/** Properties sent as numbers. */
const NUMBER_KEYS: readonly string[] = ['HeaderRow', 'MaxRows'];

/**
 * Builds the preview options from a node's properties.
 * @param properties The node's property bag.
 * @param overrides Values that replace the stored ones for this request only (for example a sheet picked in the preview).
 * @returns The options object: numbers for HeaderRow and MaxRows (when they are whole numbers), a boolean for SkipEmptyRows, strings for the rest; empty values are left out.
 * @remarks Steps: for each accepted key take the override, else the stored value; skip empty text; convert the numeric keys when the text is a whole number (an invalid number is left out so the server's default applies and the editor shows its own error); convert SkipEmptyRows "true"/"false" to a boolean.
 */
export function buildPreviewOptions(properties: Readonly<Record<string, string>>, overrides: Readonly<Record<string, string>> = {}): TablePreviewOptions {
  const options: Record<string, string | number | boolean | null> = {};
  for (const key of TABLE_PREVIEW_OPTION_KEYS) {
    const raw = (overrides[key] ?? properties[key] ?? '').toString();
    const text = raw.trim();
    if (text === '') continue;
    if (NUMBER_KEYS.includes(key)) {
      if (/^\d+$/.test(text)) options[key] = Number(text);
    } else if (key === 'SkipEmptyRows') {
      if (text === 'true' || text === 'false') options[key] = text === 'true';
    } else {
      options[key] = text;
    }
  }
  return options;
}

/** The action hint shown under a file problem, by its stable code. */
const HINTS: Readonly<Record<string, string>> = {
  ROW_COLUMN_COUNT: 'Set "If a row has a problem" to "Skip the row and list it in the result" to leave such rows out.',
  CELL_TYPE_MISMATCH: 'Change that column to Text under Column types, or set "If a row has a problem" to Skip.',
  CELL_ERROR_VALUE: 'Fix the cell in the spreadsheet, or set "If a row has a problem" to Skip.',
  CELL_FORMULA_NO_VALUE: 'Open the file in Excel, save it again, and choose it here again.',
  CELL_DATE_INVALID: 'Fix the date in the file, or set "If a row has a problem" to Skip.',
  SHEET_NOT_FOUND: 'Pick one of the sheets, or leave Sheet empty for the first visible sheet.',
  FILE_ENCODING_UNKNOWN: 'Choose the file’s encoding (for example Windows-1252) under CSV options.',
  TABLE_TOO_MANY_ROWS: 'Set "If there are more rows" to take the first rows, or split the file.',
  TABLE_TOO_LARGE: 'Keep fewer columns (Columns to keep) or fewer rows (Max rows).',
  HEADER_EMPTY: 'Name the column in the file, or tick "The file has no header row".',
  COLUMN_UNKNOWN: 'Check the names under Column types and Columns to keep against the preview columns.',
};

/**
 * The action hint for a file problem.
 * @param code The stable error code.
 * @returns A short sentence telling the author what to change, or null when there is no specific advice.
 */
export function previewHintFor(code: string): string | null {
  return HINTS[code] ?? null;
}
