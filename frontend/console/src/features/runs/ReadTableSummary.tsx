/**
 * File: ReadTableSummary.tsx
 * Added 2026-11-27 (build-tabular-file-reading, T4; mockup screen D). The run page's step detail for a Read table step
 * (`file.read_table`). The output is recognised by its shape (rows, columns and file members, or the failure shape
 * `{ errorCode, row?, column? }` with one of the step's own codes), so no node type is passed in, like ToolResultSummary.
 * Success shows the header facts (format, sheet, rows read, skipped count, a "First N rows only" badge when truncated), a table
 * of the first 50 rows ("Showing 50 of 312") and the skipped list. Failure shows the step's plain error text with its code.
 * Every value is untrusted file data and is rendered as PLAIN TEXT only: React text nodes, never HTML, never a link, and a value
 * starting with "=" (or "+", "-", "@") is shown exactly as typed in the same monospace style as any other value.
 */
import type { ReactNode } from 'react';

/** The most rows the table shows. */
export const READ_TABLE_ROWS_SHOWN = 50;

/** The stable codes a Read table failure carries (the descriptor's list). */
const READ_TABLE_CODES: ReadonlySet<string> = new Set([
  'FILE_NOT_FOUND', 'FILE_NOT_A_TABLE', 'FILE_TOO_LARGE', 'FILE_LEGACY_XLS', 'FILE_ENCRYPTED', 'FILE_MACROS', 'FILE_BINARY_WORKBOOK',
  'FILE_STRICT_XML', 'FILE_UNSAFE', 'FILE_INVALID', 'FILE_ENCODING_UNKNOWN', 'FILE_UNAVAILABLE', 'SHEET_NOT_FOUND', 'SHEET_EMPTY',
  'HEADER_EMPTY', 'HEADER_ROW_MISSING', 'TABLE_TOO_MANY_COLUMNS', 'COLUMN_UNKNOWN', 'TABLE_TOO_MANY_ROWS', 'TABLE_TOO_LARGE',
  'TABLE_READ_TIMEOUT', 'ROW_COLUMN_COUNT', 'CELL_TOO_LONG', 'CELL_TYPE_MISMATCH', 'CELL_ERROR_VALUE', 'CELL_FORMULA_NO_VALUE', 'CELL_DATE_INVALID',
]);

/** One column of a successful read. */
export interface ReadTableColumn {
  readonly field: string;
  readonly header: string;
  readonly type: string;
}

/** What the step details need from a successful Read table output. */
export interface ReadTableResult {
  readonly kind: 'result';
  readonly rows: readonly Readonly<Record<string, unknown>>[];
  readonly rowCount: number;
  readonly columns: readonly ReadTableColumn[];
  readonly truncated: boolean;
  readonly skipped: readonly { readonly row: number; readonly code: string; readonly message: string }[];
  readonly skippedCount: number;
  readonly format: string | null;
  readonly sheet: string | null;
  readonly sizeBytes: number | null;
}

/** What the step details need from a failed Read table output. */
export interface ReadTableFailure {
  readonly kind: 'failure';
  readonly errorCode: string;
  readonly row: number | null;
  readonly column: string | number | null;
}

/**
 * Reads a Read table output out of a step's output text.
 * @param output The step output text (redacted JSON), or null.
 * @param shortened True when the Gateway cut the text; it is then not valid JSON and is never read.
 * @returns A success, a failure, or null when the text is absent, shortened, not JSON, or not shaped like either.
 * @remarks Steps: refuse absent or shortened text; parse; a success needs a `rows` array, a `columns` array and a `file` object; a failure needs an `errorCode` string that is one of this step's codes; take only the members this view shows, defensively typed.
 */
export function parseReadTableOutput(output: string | null, shortened: boolean): ReadTableResult | ReadTableFailure | null {
  if (output === null || shortened) return null;
  let value: unknown;
  try {
    value = JSON.parse(output);
  } catch {
    return null;
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const root = value as Record<string, unknown>;
  if (typeof root.errorCode === 'string' && READ_TABLE_CODES.has(root.errorCode) && !('rows' in root)) {
    return {
      kind: 'failure',
      errorCode: root.errorCode,
      row: typeof root.row === 'number' ? root.row : null,
      column: typeof root.column === 'string' || typeof root.column === 'number' ? root.column : null,
    };
  }
  if (!Array.isArray(root.rows) || !Array.isArray(root.columns) || typeof root.file !== 'object' || root.file === null) return null;
  const file = root.file as Record<string, unknown>;
  const columns: ReadTableColumn[] = (root.columns as unknown[])
    .filter((c): c is Record<string, unknown> => typeof c === 'object' && c !== null && typeof (c as Record<string, unknown>).field === 'string')
    .map((c) => ({ field: String(c.field), header: typeof c.header === 'string' ? c.header : String(c.field), type: typeof c.type === 'string' ? c.type : 'text' }));
  const skipped = Array.isArray(root.skipped)
    ? (root.skipped as unknown[])
        .filter((s): s is Record<string, unknown> => typeof s === 'object' && s !== null)
        .map((s) => ({ row: typeof s.row === 'number' ? s.row : 0, code: typeof s.code === 'string' ? s.code : '', message: typeof s.message === 'string' ? s.message : '' }))
    : [];
  const rows = (root.rows as unknown[]).filter((r): r is Record<string, unknown> => typeof r === 'object' && r !== null && !Array.isArray(r));
  return {
    kind: 'result',
    rows,
    rowCount: typeof root.rowCount === 'number' ? root.rowCount : rows.length,
    columns,
    truncated: root.truncated === true,
    skipped,
    skippedCount: typeof root.skippedCount === 'number' ? root.skippedCount : skipped.length,
    format: typeof file.format === 'string' ? file.format : null,
    sheet: typeof file.sheet === 'string' && file.sheet !== '' ? file.sheet : null,
    sizeBytes: typeof file.sizeBytes === 'number' ? file.sizeBytes : null,
  };
}

/**
 * Takes the plain error text out of a failed attempt's message.
 * @param code The failure's code.
 * @param messages The attempts' error messages (`CODE: text`).
 * @returns The text after `CODE: `, or null when no attempt carries one.
 */
function failureText(code: string, messages: readonly (string | null)[]): string | null {
  const prefix = `${code}: `;
  const m = messages.find((x): x is string => typeof x === 'string' && x.startsWith(prefix));
  return m ? m.slice(prefix.length) : null;
}

/**
 * Shows one cell value as plain text.
 * @param value The JSON value.
 * @returns Empty text for null, JSON text for an object, `String(value)` otherwise.
 */
function cellText(value: unknown): string {
  if (value === null || value === undefined) return '';
  if (typeof value === 'object') return JSON.stringify(value);
  return String(value);
}

/** A labelled fact line. */
function Fact({ label, children, testId }: { label: string; children: ReactNode; testId?: string }) {
  return (
    <>
      <dt className="text-ink-soft">{label}</dt>
      <dd className="text-ink" data-testid={testId}>
        {children}
      </dd>
    </>
  );
}

/**
 * The step detail of a Read table step.
 * @param props The parsed output and the attempts' error messages (for a failure's plain text).
 * @returns A labelled section: facts, rows table and skipped list, or the error text and code.
 */
export function ReadTableSummary({ result, errorMessages = [] }: { result: ReadTableResult | ReadTableFailure; errorMessages?: readonly (string | null)[] }) {
  if (result.kind === 'failure') {
    const text = failureText(result.errorCode, errorMessages);
    return (
      <section className="flex flex-col gap-1" data-testid="read-table-summary" aria-label="Read table result">
        <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">Read table</h4>
        <div className="rounded-md border border-danger bg-danger-tint px-3 py-2" role="alert" data-testid="read-table-error">
          {text && <p className="text-ink">{text}</p>}
          <p className="text-xs text-ink-soft">
            <span className="font-mono font-medium" data-testid="read-table-error-code">
              {result.errorCode}
            </span>
            {result.row !== null && <span> · row {result.row}</span>}
            {result.column !== null && <span> · column {String(result.column)}</span>}
          </p>
        </div>
      </section>
    );
  }

  const shown = result.rows.slice(0, READ_TABLE_ROWS_SHOWN);
  return (
    <section className="flex flex-col gap-2" data-testid="read-table-summary" aria-label="Read table result">
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">Read table</h4>
      <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-0.5">
        {result.format && <Fact label="Format">{result.format === 'xlsx' ? 'Excel' : result.format === 'csv' ? 'CSV' : result.format}</Fact>}
        {result.sheet && <Fact label="Sheet">{result.sheet}</Fact>}
        <Fact label="Rows read" testId="read-table-rows-read">
          {result.rowCount.toLocaleString()}
          {result.truncated && (
            <span className="ml-2 rounded-sm bg-warning-tint px-1.5 py-0.5 text-xs text-warning" data-testid="read-table-truncated">
              First {result.rowCount.toLocaleString()} rows only
            </span>
          )}
        </Fact>
        <Fact label="Skipped" testId="read-table-skipped-count">
          {result.skippedCount.toLocaleString()}
        </Fact>
      </dl>

      {result.columns.length > 0 && (
        <div className="max-h-72 overflow-auto rounded-sm border border-line" tabIndex={0} aria-label="Rows read">
          <table className="w-full border-collapse text-left text-xs" data-testid="read-table-rows">
            <thead className="bg-surface-2">
              <tr>
                <th scope="col" className="px-2 py-1 font-medium text-ink-soft">
                  Row
                </th>
                {result.columns.map((c) => (
                  <th key={c.field} scope="col" className="px-2 py-1 font-medium text-ink">
                    {c.header}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {shown.map((row, i) => (
                <tr key={i} className="border-t border-line">
                  <td className="px-2 py-1 font-mono text-ink-muted">{cellText(row._row)}</td>
                  {result.columns.map((c) => (
                    <td key={c.field} className="max-w-[16rem] truncate px-2 py-1 font-mono text-ink" title={cellText(row[c.field])}>
                      {cellText(row[c.field])}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <p className="text-xs text-ink-muted" data-testid="read-table-showing">
        Showing {shown.length.toLocaleString()} of {result.rowCount.toLocaleString()}
      </p>

      {result.skipped.length > 0 && (
        <div className="flex flex-col gap-1" data-testid="read-table-skipped">
          <h5 className="text-xs font-medium text-ink-soft">Skipped rows</h5>
          <ul className="flex flex-col gap-0.5 text-xs text-ink">
            {result.skipped.map((s) => (
              <li key={`${s.row}-${s.code}`}>
                <span className="font-mono text-ink-muted">Row {s.row}</span> {s.message}
              </li>
            ))}
          </ul>
          {result.skippedCount > result.skipped.length && <p className="text-xs text-ink-muted">Showing {result.skipped.length} of {result.skippedCount.toLocaleString()} skipped rows.</p>}
        </div>
      )}
    </section>
  );
}
