// File: TablePreviewPanel.tsx
// Added 2026-11-27 (build-tabular-file-reading, T4; mockup screen C). The "Try with a sample file" panel under the Read table
// step's options. The author picks a local .csv or .xlsx file; the Console checks its size (16 MB) in the browser, sends it with the
// step's options to the preview route, and shows what the Read table step would produce: a status line, the first 20 rows with
// each column's header, its binding name ({{item.Field}}) and type, the skipped rows, and, when the file fails, the step's own
// error text with an action hint. The server stores nothing and returns no file name; the name shown here is read in the
// browser only and is never sent (the client sends the file under the neutral name "sample"). Every value is shown as text.
// The panel tells its parent the columns it learned (so the editor's pickers and Output box can offer them) and the sheet
// the author picks (which fills the Sheet field).

import { useRef, useState, type ChangeEvent } from 'react';
import { TABLE_PREVIEW_MAX_FILE_BYTES, type ITablePreviewClient, type TablePreviewOptions, type TablePreviewResult } from '@/shared/api/ITablePreviewClient';
import { tablePreviewErrorText } from '@/shared/api/tablePreviewErrors';
import { previewHintFor } from '../../domain/readTable/previewOptions';
import { TABLE_TYPE_LABELS, type TableColumnType } from '../../domain/readTable/tableOptions';

/** Props of the preview panel. */
export interface TablePreviewPanelProps {
  readonly client: ITablePreviewClient;
  readonly projectId: string;
  /** Builds the options for one request from the step as it is now; `overrides` replace stored values for that request only. */
  readonly buildOptions: (overrides?: Readonly<Record<string, string>>) => TablePreviewOptions;
  /** Called with the latest successful result (or null when cleared or failed) so the editor can offer its columns. */
  readonly onResult: (result: TablePreviewResult | null) => void;
  /** Called when the author picks a sheet in the preview; the parent stores it in the Sheet property. */
  readonly onSheetPick: (sheet: string) => void;
}

/** What the panel is showing. */
type PanelState =
  | { readonly kind: 'idle' }
  | { readonly kind: 'loading' }
  | { readonly kind: 'request-error'; readonly text: string }
  | { readonly kind: 'ready'; readonly result: TablePreviewResult };

const FORMAT_LABEL: Readonly<Record<string, string>> = { csv: 'CSV', xlsx: 'Excel' };

/**
 * Shows one cell value as plain text.
 * @param value The JSON value.
 * @returns The text to show: empty for null, JSON text for an object, `String(value)` otherwise. Never HTML.
 */
function cellText(value: unknown): string {
  if (value === null || value === undefined) return '';
  if (typeof value === 'object') return JSON.stringify(value);
  return String(value);
}

/**
 * The sample-file panel.
 * @param props The client, the project, the option builder and the two callbacks.
 * @returns The button, the help line, and the result of the last check.
 * @remarks
 * Steps:
 * 1. Choosing a file: refuse one over 16 MB at once (no request); otherwise remember the File (browser memory only) and run the check.
 * 2. Run: show "Checking", call the client with the options built now; a refusal is worded by `tablePreviewErrorText`; a file problem comes back as `result.error`.
 * 3. On success tell the parent the result (its columns) and show it; on any failure tell the parent null.
 * 4. Picking another sheet reports it to the parent and re-checks with that sheet for this request.
 * 5. "Check again" re-runs the same file with the options as they are now.
 */
export function TablePreviewPanel({ client, projectId, buildOptions, onResult, onSheetPick }: TablePreviewPanelProps) {
  const [state, setState] = useState<PanelState>({ kind: 'idle' });
  const [fileName, setFileName] = useState<string | null>(null);
  const fileRef = useRef<File | null>(null);
  const inputRef = useRef<HTMLInputElement | null>(null);

  /** Sends the remembered file with the current options. */
  const run = async (overrides?: Readonly<Record<string, string>>) => {
    const file = fileRef.current;
    if (!file) return;
    setState({ kind: 'loading' });
    try {
      const result = await client.preview(projectId, file, buildOptions(overrides));
      onResult(result.error ? null : result);
      setState({ kind: 'ready', result });
    } catch (e) {
      onResult(null);
      setState({ kind: 'request-error', text: tablePreviewErrorText(e) });
    }
  };

  /** Handles a chosen file: size check in the browser first, then the check itself. */
  const onChoose = (e: ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0] ?? null;
    e.target.value = '';
    if (!file) return;
    fileRef.current = null;
    setFileName(file.name);
    if (file.size > TABLE_PREVIEW_MAX_FILE_BYTES) {
      onResult(null);
      setState({ kind: 'request-error', text: 'The file is larger than 16 MB.' });
      return;
    }
    fileRef.current = file;
    void run();
  };

  const result = state.kind === 'ready' ? state.result : null;
  const file = result?.file ?? null;
  const extraSheets = file ? Math.max(0, file.sheets.length - 1) : 0;

  return (
    <div className="flex flex-col gap-2 border-t border-line pt-3" data-testid="table-preview-panel">
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className="btn-secondary btn-sm" onClick={() => inputRef.current?.click()} disabled={state.kind === 'loading'}>
          Try with a sample file…
        </button>
        {fileRef.current && state.kind !== 'loading' && (
          <button type="button" className="btn-secondary btn-sm" onClick={() => void run()}>
            Check again
          </button>
        )}
        <input ref={inputRef} type="file" accept=".csv,.xlsx" className="sr-only" aria-label="Sample file" data-testid="table-preview-file" onChange={onChoose} tabIndex={-1} />
      </div>
      <p className="text-xs text-ink-muted">The file stays on this computer except for the check, and nothing is saved.</p>

      {state.kind === 'loading' && (
        <p className="text-xs text-ink-soft" role="status" data-testid="table-preview-loading">
          Checking the file…
        </p>
      )}

      {state.kind === 'request-error' && (
        <p className="rounded-sm border border-danger bg-danger-tint px-2 py-1 text-xs text-danger" role="alert" data-testid="table-preview-request-error">
          {state.text}
        </p>
      )}

      {result && result.error && (
        <div className="flex flex-col gap-1 rounded-sm border border-danger bg-danger-tint px-2 py-1 text-xs" role="alert" data-testid="table-preview-file-error">
          <p className="text-danger">{result.error.message}</p>
          {previewHintFor(result.error.code) && <p className="text-ink-soft">{previewHintFor(result.error.code)}</p>}
          <p className="font-mono text-ink-muted">{result.error.code}</p>
        </div>
      )}

      {result && !result.error && (
        <div className="flex flex-col gap-2" data-testid="table-preview-result">
          <p className="text-xs text-ink" data-testid="table-preview-status">
            {[
              fileName,
              file ? FORMAT_LABEL[file.format] ?? file.format : null,
              file?.sheet ? `sheet ${file.sheet}${extraSheets > 0 ? ` (${extraSheets} more sheet${extraSheets === 1 ? '' : 's'})` : ''}` : null,
              `${result.rowCount.toLocaleString()} row${result.rowCount === 1 ? '' : 's'}`,
              result.skippedCount > 0 ? `${result.skippedCount.toLocaleString()} skipped` : null,
              result.truncated ? 'first rows only' : null,
            ]
              .filter((p): p is string => p !== null)
              .join(' · ')}
          </p>

          {file && file.sheets.length > 1 && (
            <label className="flex flex-col gap-1 text-xs text-ink-soft">
              Sheet
              <select
                className="rounded-sm border border-border bg-surface px-2 py-1 text-sm text-ink"
                value={file.sheet ?? ''}
                onChange={(e) => {
                  onSheetPick(e.target.value);
                  void run({ Sheet: e.target.value });
                }}
                data-testid="table-preview-sheet"
              >
                {file.sheets.map((s) => (
                  <option key={s.name} value={s.name}>
                    {s.name}
                    {s.hidden ? ' (hidden)' : ''}
                  </option>
                ))}
              </select>
            </label>
          )}

          <div className="max-h-64 overflow-auto rounded-sm border border-line" tabIndex={0} aria-label="First rows of the sample file">
            <table className="w-full border-collapse text-left text-xs" data-testid="table-preview-table">
              <thead className="bg-surface-2 align-top">
                <tr>
                  <th scope="col" className="px-2 py-1 font-medium text-ink-soft">
                    Row
                  </th>
                  {result.columns.map((c) => (
                    <th key={c.field} scope="col" className="px-2 py-1 font-medium text-ink">
                      <span className="block">{c.header}</span>
                      <span className="block font-mono font-normal text-ink-muted">{`{{item.${c.field}}}`}</span>
                      <span className="mt-0.5 inline-block rounded-sm bg-surface px-1 text-[10px] font-normal text-ink-soft" data-testid={`table-preview-type-${c.field}`}>
                        {TABLE_TYPE_LABELS[c.type as TableColumnType] ?? c.type}
                      </span>
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {result.rows.map((row, i) => (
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
          <p className="text-[10px] text-ink-muted">
            Showing the first {result.rows.length} of {result.rowCount.toLocaleString()} rows.
          </p>

          {result.skipped.length > 0 && (
            <div className="flex flex-col gap-1" data-testid="table-preview-skipped">
              <h4 className="text-[10px] font-semibold uppercase tracking-wide text-ink-muted">Skipped rows</h4>
              <ul className="flex flex-col gap-0.5 text-xs text-ink">
                {result.skipped.map((s) => (
                  <li key={`${s.row}-${s.code}`}>
                    <span className="font-mono text-ink-muted">Row {s.row}</span> {s.message}
                  </li>
                ))}
              </ul>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
