// File: readTableNodeType.ts
// The "file.read_table" node type ("Read table", build-tabular-file-reading, T4): reads a CSV or Excel (.xlsx) file the run may
// read (an email attachment, or a file an earlier step downloaded) into rows that a For Each step can loop over. It is read
// only: it writes no file, and nothing in the file is run (a formula is never calculated; every value is data).
//   * ArtifactId is the one bindable property (usually {{input.attachments[0].artifactId}} or {{item.artifactId}}); every
//     other property is config, authored once.
//   * Property keys, types, defaults and allowed values match the Agent Runner's descriptor in nodeTypes.server.json exactly
//     (the parity test compares them). The type offers no retry keys: a file read is deterministic.
//   * SkipEmptyRows is an enum "true"/"false" on the server; the editor shows it as a checkbox but stores those two words.
//   * The output names (rows, rowCount, columns, truncated, skipped, skippedCount, file, untrusted) are the exact JSON names the
//     runner emits. The field names inside each row come from the file's header and are shown by the editor's preview.
// Studio mirrors the server's promotion rule (ArtifactId required) and checks option shapes; whether the file exists and is
// readable is only known when the step runs, and its refusals carry stable codes (FILE_NOT_FOUND, FILE_MACROS, ...).

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import { columnTypeProblems, dateFormatProblem, headerRowProblem, maxRowsProblem, parseColumnList, TABLE_MAX_LINES } from '../readTable/tableOptions';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';
import { CONTINUE_ON_FAILURE_SCHEMA } from './retryPolicy';

/** Must match the Agent Runner's file.read_table executor node type. */
export const READ_TABLE_TYPE_ID = 'file.read_table';

/** The property keys, shared with the editor and tests so the spelling lives in one place. */
export const READ_TABLE_KEYS = {
  file: 'ArtifactId',
  format: 'Format',
  sheet: 'Sheet',
  headerRow: 'HeaderRow',
  delimiter: 'Delimiter',
  encoding: 'Encoding',
  columnTypes: 'ColumnTypes',
  decimalSeparator: 'DecimalSeparator',
  dateFormat: 'DateFormat',
  columns: 'Columns',
  maxRows: 'MaxRows',
  ifMoreRows: 'IfMoreRows',
  onBadRow: 'OnBadRow',
  skipEmptyRows: 'SkipEmptyRows',
} as const;

const schema: JsonSchema = {
  ArtifactId: {
    type: 'string',
    title: 'File',
    required: true,
    role: 'input',
    bindable: true,
    quickPicks: 'file',
    placeholder: 'Pick the file, for example the first email attachment',
    requiredMessage: 'Choose the file to read.',
    description: 'The file must belong to this run: an email attachment or a file an earlier step downloaded.',
  },
  // The editor renders Format and every option below as one grouped form (picker 'table' on the first, 'tableOption' on the rest).
  Format: { type: 'enum', title: 'Format', default: 'auto', role: 'config', enumValues: ['auto', 'csv', 'xlsx'], picker: 'table', description: 'Auto looks at the file.' },
  Sheet: { type: 'string', title: 'Sheet', role: 'config', picker: 'tableOption', description: 'Excel only. Empty means the first visible sheet.' },
  HeaderRow: { type: 'number', title: 'Header row', default: '1', role: 'config', picker: 'tableOption', description: 'The row that holds the column names (0 to 100). 0 means the file has no header row.' },
  Delimiter: { type: 'enum', title: 'Delimiter', default: 'auto', role: 'config', enumValues: ['auto', 'comma', 'semicolon', 'tab', 'pipe'], picker: 'tableOption', description: 'CSV only.' },
  Encoding: { type: 'enum', title: 'Encoding', default: 'auto', role: 'config', enumValues: ['auto', 'utf-8', 'utf-16', 'windows-1252'], picker: 'tableOption', description: 'CSV only.' },
  ColumnTypes: { type: 'string', title: 'Column types', role: 'config', multiline: true, picker: 'tableOption', description: 'One "name = type" per line. Types: text, number, integer, boolean, date, datetime.' },
  DecimalSeparator: { type: 'enum', title: 'Decimal separator', default: 'dot', role: 'config', enumValues: ['dot', 'comma'], picker: 'tableOption', description: 'How text becomes a number.' },
  DateFormat: { type: 'string', title: 'Date format', role: 'config', picker: 'tableOption', description: 'Optional exact format for text dates, for example dd/MM/yyyy.' },
  Columns: { type: 'string', title: 'Columns to keep', role: 'config', multiline: true, picker: 'tableOption', description: 'One column name per line. Empty keeps every column.' },
  MaxRows: { type: 'number', title: 'Max rows', default: '500', role: 'config', picker: 'tableOption', description: 'A For Each step loops at most 500 items.' },
  IfMoreRows: { type: 'enum', title: 'If there are more rows', default: 'fail', role: 'config', enumValues: ['fail', 'takeFirst'], picker: 'tableOption', description: 'Stop with an error, or take the first rows and mark the result truncated.' },
  OnBadRow: { type: 'enum', title: 'If a row has a problem', default: 'fail', role: 'config', enumValues: ['fail', 'skip'], picker: 'tableOption', description: 'Stop with an error, or skip the row and list it in the result.' },
  SkipEmptyRows: { type: 'enum', title: 'Skip empty rows', default: 'true', role: 'config', enumValues: ['true', 'false'], picker: 'tableOption', description: 'A row whose cells are all empty is left out.' },
  ...CONTINUE_ON_FAILURE_SCHEMA,
};

/** What a Read table step produces (the exact names the Agent Runner emits). */
const outputSchema: JsonSchema = {
  rows: { type: 'array', title: 'Rows (one object per data row: _row and one member per column)', role: 'output' },
  rowCount: { type: 'number', title: 'Row count', role: 'output' },
  columns: { type: 'array', title: 'Columns (field, header, type, index)', role: 'output' },
  truncated: { type: 'boolean', title: 'Truncated (more rows than Max rows)', role: 'output' },
  skipped: { type: 'array', title: 'Skipped rows (row, code, message)', role: 'output' },
  skippedCount: { type: 'number', title: 'Skipped row count', role: 'output' },
  file: { type: 'object', title: 'File facts (format, sheet, delimiter, encoding)', role: 'output' },
  untrusted: { type: 'boolean', title: 'Untrusted (always true: values are data)', role: 'output' },
};

/**
 * The canvas sub-label of a Read table node.
 * @param node The node.
 * @returns "CSV or Excel to rows" until a format, sheet or header row is set; then "Sheet Invoices, header row 1" (Excel) or "CSV, header row 1".
 * @remarks Steps: read Format (default auto), Sheet and HeaderRow (default 1); nothing set shows the plain default text; a sheet with a non-CSV format reads "Sheet X, header row N"; CSV reads "CSV, header row N"; Excel with no sheet reads "Excel, header row N".
 */
export function readTableSubLabel(node: GraphNode): string {
  const format = (node.properties.Format ?? '').trim() || 'auto';
  const sheet = (node.properties.Sheet ?? '').trim();
  const header = (node.properties.HeaderRow ?? '').trim();
  const configured = format !== 'auto' || sheet !== '' || header !== '';
  if (!configured) return 'CSV or Excel to rows';
  const headerText = header === '0' ? 'no header row' : `header row ${header === '' ? '1' : header}`;
  if (sheet !== '' && format !== 'csv') return `Sheet ${sheet}, ${headerText}`;
  if (format === 'csv') return `CSV, ${headerText}`;
  if (format === 'xlsx') return `Excel, ${headerText}`;
  return `CSV or Excel, ${headerText}`;
}

/** The "file.read_table" node type definition. */
export const readTableNodeType: INodeTypeDefinition = {
  typeId: READ_TABLE_TYPE_ID,
  category: 'action',
  displayName: 'Read table',
  paletteGroup: 'Actions',
  glyph: 'table',
  subLabel: 'CSV or Excel to rows',
  /** Offers the dynamic canvas sub-label. */
  subLabelFor: readTableSubLabel,
  /** Exposes the file binding and the grouped options to the property editor. */
  getPropertySchema: () => schema,
  /** Documents the rows result as this node's output. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a file.read_table node.
   *
   * Steps:
   * 1. Generic schema check: ArtifactId required (the server's promotion rule), enum values within their allowed sets.
   * 2. HeaderRow, when set, is a whole number from 0 to 100: TABLE_HEADER_ROW_INVALID.
   * 3. MaxRows, when set, is a whole number from 1 to 500: TABLE_MAX_ROWS_INVALID.
   * 4. DateFormat uses only the allowed characters and at most 40: TABLE_DATE_FORMAT_INVALID.
   * 5. ColumnTypes lines each end in a known type and number at most 200; Columns has at most 200 names: TABLE_COLUMN_TYPES_INVALID, TABLE_COLUMNS_INVALID.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, READ_TABLE_TYPE_ID);
    const blocking = (code: string, message: string) => issues.push({ severity: 'blocking', code, message, nodeId: node.nodeId });
    const p = node.properties;

    const header = headerRowProblem(p.HeaderRow ?? '');
    if (header) blocking('TABLE_HEADER_ROW_INVALID', `Read table "${node.nodeId}": ${header}`);
    const max = maxRowsProblem(p.MaxRows ?? '');
    if (max) blocking('TABLE_MAX_ROWS_INVALID', `Read table "${node.nodeId}": ${max}`);
    const date = dateFormatProblem(p.DateFormat ?? '');
    if (date) blocking('TABLE_DATE_FORMAT_INVALID', `Read table "${node.nodeId}": ${date}`);
    const typeProblems = columnTypeProblems(p.ColumnTypes ?? '');
    if (typeProblems.length > 0) blocking('TABLE_COLUMN_TYPES_INVALID', `Read table "${node.nodeId}": ${typeProblems[0]}`);
    if (parseColumnList(p.Columns ?? '').length > TABLE_MAX_LINES) blocking('TABLE_COLUMNS_INVALID', `Read table "${node.nodeId}" keeps at most ${TABLE_MAX_LINES} columns.`);
    return issues;
  },
};
