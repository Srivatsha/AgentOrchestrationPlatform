// File: ReadTableEditor.tsx
// Added 2026-11-27 (build-tabular-file-reading, T4; mockup screens B and C). The grouped options form of the Read table step:
// Format (Auto / CSV / Excel), the Excel options (Sheet), the CSV options (Delimiter, Encoding), Header row with a "no header
// row" checkbox, Column types (a small table, collapsible), Decimal separator and Date format, Columns to keep (collapsible),
// the Rows group (Max rows, If there are more rows, If a row has a problem, Skip empty rows) and the Output info box. The
// File field above it is the ordinary bindable property (with its quick picks). The editor stores values exactly in the
// server descriptor's forms: ColumnTypes as `name = type` lines, Columns as one name per line, Skip empty rows as the words
// "true"/"false". When the user may author workflows and the project is known, the sample-file preview sits under it and its
// columns feed the pickers and the Output box; typed names are always accepted.
// NodePropertyEditor mounts this once, in place of the Format property (schema hint `picker: 'table'`); the other option
// properties (`picker: 'tableOption'`) render nothing on their own.

import { useMemo, useState } from 'react';
import type { ITablePreviewClient, TablePreviewResult } from '@/shared/api/ITablePreviewClient';
import { IconCopy } from '@/shared/ui/icons';
import { buildPreviewOptions } from '../../domain/readTable/previewOptions';
import {
  columnTypeProblems,
  dateFormatProblem,
  formatColumnList,
  formatColumnTypes,
  headerRowProblem,
  maxRowsProblem,
  parseColumnList,
  parseColumnTypes,
  TABLE_COLUMN_TYPES,
  TABLE_MAX_LINES,
  TABLE_TYPE_LABELS,
  type ColumnTypeRow,
} from '../../domain/readTable/tableOptions';
import type { GraphNode } from '../../domain/types';
import { TablePreviewPanel } from './TablePreviewPanel';

/** Props of the Read table options form. */
export interface ReadTableEditorProps {
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
  /** The preview client; the preview panel is offered only with one, a project, and `canPreview`. */
  readonly previewClient?: ITablePreviewClient;
  readonly projectId?: string | null;
  /** Whether the user holds `workflows.author` (the preview needs it). */
  readonly canPreview?: boolean;
}

const fieldClass = 'rounded-sm border border-border bg-surface px-2 py-1 text-sm text-ink';
const labelClass = 'text-xs text-ink-soft';
const helpClass = 'text-xs text-ink-muted';
const errorClass = 'rounded-sm bg-danger-tint px-2 py-1 text-xs text-danger';

/** The wording of each stored enum value. */
const FORMAT_CHOICES: ReadonlyArray<readonly [string, string]> = [
  ['auto', 'Auto'],
  ['csv', 'CSV'],
  ['xlsx', 'Excel'],
];
const DELIMITER_CHOICES: ReadonlyArray<readonly [string, string]> = [
  ['auto', 'Auto'],
  ['comma', 'Comma'],
  ['semicolon', 'Semicolon'],
  ['tab', 'Tab'],
  ['pipe', 'Pipe'],
];
const ENCODING_CHOICES: ReadonlyArray<readonly [string, string]> = [
  ['auto', 'Auto'],
  ['utf-8', 'UTF-8'],
  ['utf-16', 'UTF-16'],
  ['windows-1252', 'Windows-1252'],
];

/** A group heading inside the form. */
function GroupTitle({ children }: { children: string }) {
  return <h4 className="text-[10px] font-semibold uppercase tracking-wide text-ink-muted">{children}</h4>;
}

/**
 * The Read table options form.
 * @param props The node, the change callback and the optional preview wiring.
 * @returns The grouped options, the Output info box and (when allowed) the sample-file preview.
 * @remarks
 * Steps:
 * 1. Read each option with its descriptor default when the node has no stored value (Format auto, Header row 1, Max rows 500, Skip empty rows true ...).
 * 2. Show Sheet for Auto and Excel; Delimiter and Encoding for Auto and CSV.
 * 3. Header row: a number field plus a checkbox that stores 0 (and 1 when cleared).
 * 4. Column types: parse the stored text into rows, edit them, write back as `name = type` lines; a row without a type shows its error.
 * 5. Columns to keep: a text area (one name per line) plus a checkbox per preview column that adds or removes that name.
 * 6. Rows group: Max rows, two radios, and the Skip empty rows checkbox storing "true" or "false".
 * 7. Output box: where the rows are and, after a preview, each column as `Header → {{item.Field}} (type)` with a copy button.
 * 8. The preview panel, only for users who can author in a known project.
 */
export function ReadTableEditor({ node, onPropertyChange, previewClient, projectId, canPreview = false }: ReadTableEditorProps) {
  const props = node.properties;
  const [preview, setPreview] = useState<TablePreviewResult | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const id = (key: string) => `prop-${node.nodeId}-${key}`;
  const get = (key: string, fallback: string) => {
    const v = props[key];
    return v === undefined || v === '' ? fallback : v;
  };

  const format = get('Format', 'auto');
  const showExcel = format === 'auto' || format === 'xlsx';
  const showCsv = format === 'auto' || format === 'csv';
  const headerRowText = props.HeaderRow ?? '';
  const noHeader = headerRowText.trim() === '0';
  const headerProblem = headerRowProblem(headerRowText);
  const maxRowsText = props.MaxRows ?? '';
  const maxProblem = maxRowsProblem(maxRowsText);
  const dateProblem = dateFormatProblem(props.DateFormat ?? '');
  const savedTypeRows = useMemo(() => parseColumnTypes(props.ColumnTypes ?? ''), [props.ColumnTypes]);
  // A row with no name yet cannot be stored (the text form has no line for it), so it lives here until the author names it.
  const [draftRow, setDraftRow] = useState<ColumnTypeRow | null>(null);
  const typeRows = draftRow ? [...savedTypeRows, draftRow] : savedTypeRows;
  const typeProblems = columnTypeProblems(props.ColumnTypes ?? '');
  const keptColumns = useMemo(() => parseColumnList(props.Columns ?? ''), [props.Columns]);
  const previewColumns = preview?.columns ?? [];
  const suggestions = previewColumns.map((c) => c.field);
  const skipEmpty = get('SkipEmptyRows', 'true') !== 'false';

  /** Stores the column-type rows as text; a row still without a name stays in the editor as the draft row. */
  const setTypeRows = (rows: readonly ColumnTypeRow[]) => {
    setDraftRow(rows.find((r) => r.name.trim() === '') ?? null);
    onPropertyChange('ColumnTypes', formatColumnTypes(rows));
  };

  /** Copies a binding to the clipboard and remembers which one for the button label. */
  const copyBinding = (text: string) => {
    void navigator.clipboard?.writeText(text);
    setCopied(text);
  };

  /** One segmented / radio group of stored enum values. */
  const choiceRow = (key: string, label: string, choices: ReadonlyArray<readonly [string, string]>, fallback: string) => (
    <fieldset className="flex flex-col gap-1">
      <legend className={labelClass}>{label}</legend>
      <div className="flex flex-wrap gap-1" role="radiogroup" aria-label={label}>
        {choices.map(([value, text]) => {
          const selected = get(key, fallback) === value;
          return (
            <label
              key={value}
              className={`cursor-pointer rounded-sm border px-2 py-1 text-xs focus-within:ring-2 focus-within:ring-focus ${selected ? 'border-accent bg-accent-tint text-ink' : 'border-border bg-surface text-ink-soft'}`}
            >
              <input type="radio" name={id(key)} value={value} checked={selected} onChange={() => onPropertyChange(key, value)} className="sr-only" />
              {text}
            </label>
          );
        })}
      </div>
    </fieldset>
  );

  /** A labelled select of stored values. */
  const selectRow = (key: string, label: string, choices: ReadonlyArray<readonly [string, string]>, fallback: string) => (
    <div className="flex flex-col gap-1">
      <label htmlFor={id(key)} className={labelClass}>
        {label}
      </label>
      <select id={id(key)} className={fieldClass} value={get(key, fallback)} onChange={(e) => onPropertyChange(key, e.target.value)}>
        {choices.map(([value, text]) => (
          <option key={value} value={value}>
            {text}
          </option>
        ))}
      </select>
    </div>
  );

  /** A two-option radio list with a full sentence per option. */
  const sentenceRadios = (key: string, label: string, options: ReadonlyArray<readonly [string, string]>) => (
    <fieldset className="flex flex-col gap-1">
      <legend className={labelClass}>{label}</legend>
      {options.map(([value, text]) => (
        <label key={value} className="flex items-start gap-2 text-sm text-ink">
          <input type="radio" name={id(key)} value={value} checked={get(key, options[0][0]) === value} onChange={() => onPropertyChange(key, value)} className="mt-1" />
          {text}
        </label>
      ))}
    </fieldset>
  );

  const canShowPreview = canPreview && previewClient !== undefined && typeof projectId === 'string' && projectId !== '';

  return (
    <div className="flex flex-col gap-3" data-testid="read-table-editor">
      {choiceRow('Format', 'Format', FORMAT_CHOICES, 'auto')}
      <p className={helpClass}>Auto looks at the file.</p>

      {showExcel && (
        <div className="flex flex-col gap-1" data-testid="read-table-excel-options">
          <GroupTitle>Excel options</GroupTitle>
          <label htmlFor={id('Sheet')} className={labelClass}>
            Sheet
          </label>
          <input id={id('Sheet')} type="text" className={fieldClass} placeholder="First visible sheet" value={props.Sheet ?? ''} onChange={(e) => onPropertyChange('Sheet', e.target.value)} />
        </div>
      )}

      {showCsv && (
        <div className="flex flex-col gap-2" data-testid="read-table-csv-options">
          <GroupTitle>CSV options</GroupTitle>
          {selectRow('Delimiter', 'Delimiter', DELIMITER_CHOICES, 'auto')}
          {selectRow('Encoding', 'Encoding', ENCODING_CHOICES, 'auto')}
        </div>
      )}

      <div className="flex flex-col gap-1">
        <label htmlFor={id('HeaderRow')} className={labelClass}>
          Header row
        </label>
        <input
          id={id('HeaderRow')}
          type="number"
          min={0}
          max={100}
          className={fieldClass}
          value={noHeader ? '0' : headerRowText === '' ? '1' : headerRowText}
          disabled={noHeader}
          onChange={(e) => onPropertyChange('HeaderRow', e.target.value)}
        />
        <label className="flex items-center gap-2 text-sm text-ink">
          <input type="checkbox" checked={noHeader} onChange={(e) => onPropertyChange('HeaderRow', e.target.checked ? '0' : '1')} />
          The file has no header row
        </label>
        <p className={helpClass}>Without a header row the columns are named column1, column2, ...</p>
        {headerProblem && (
          <p className={errorClass} role="alert">
            {headerProblem}
          </p>
        )}
      </div>

      <details className="rounded-sm border border-line" data-testid="read-table-column-types">
        <summary className="cursor-pointer select-none px-2 py-1 text-sm text-ink">Column types{typeRows.length > 0 ? ` (${typeRows.length})` : ''}</summary>
        <div className="flex flex-col gap-2 p-2">
          <datalist id={id('column-names')}>
            {suggestions.map((s) => (
              <option key={s} value={s} />
            ))}
          </datalist>
          {typeRows.map((row, i) => (
            <div key={i} className="flex items-center gap-1">
              <input
                type="text"
                list={id('column-names')}
                aria-label={`Column ${i + 1} name`}
                className={`${fieldClass} min-w-0 flex-1`}
                value={row.name}
                onChange={(e) => setTypeRows(typeRows.map((r, j) => (j === i ? { ...r, name: e.target.value } : r)))}
              />
              <select
                aria-label={`Column ${i + 1} type`}
                className={fieldClass}
                value={row.type}
                onChange={(e) => setTypeRows(typeRows.map((r, j) => (j === i ? { ...r, type: e.target.value } : r)))}
              >
                <option value="">Choose a type</option>
                {TABLE_COLUMN_TYPES.map((t) => (
                  <option key={t} value={t}>
                    {TABLE_TYPE_LABELS[t]}
                  </option>
                ))}
              </select>
              <button type="button" className="btn-secondary btn-sm" aria-label={`Remove column type ${i + 1}`} onClick={() => setTypeRows(typeRows.filter((_, j) => j !== i))}>
                Remove
              </button>
            </div>
          ))}
          <div>
            <button
              type="button"
              className="btn-secondary btn-sm"
              disabled={typeRows.length >= TABLE_MAX_LINES || draftRow !== null}
              onClick={() => setDraftRow({ name: '', type: '' })}
            >
              Add column type
            </button>
          </div>
          {typeProblems.map((p) => (
            <p key={p} className={errorClass} role="alert">
              {p}
            </p>
          ))}
          {selectRow('DecimalSeparator', 'Decimal separator', [['dot', 'Dot 1234.56'], ['comma', 'Comma 1234,56']], 'dot')}
          <div className="flex flex-col gap-1">
            <label htmlFor={id('DateFormat')} className={labelClass}>
              Date format
            </label>
            <input id={id('DateFormat')} type="text" className={fieldClass} placeholder="ISO, for example 2026-11-27" value={props.DateFormat ?? ''} onChange={(e) => onPropertyChange('DateFormat', e.target.value)} />
            <p className={helpClass}>For dates like 27/11/2026 write dd/MM/yyyy.</p>
            {dateProblem && (
              <p className={errorClass} role="alert">
                {dateProblem}
              </p>
            )}
          </div>
        </div>
      </details>

      <details className="rounded-sm border border-line" data-testid="read-table-columns">
        <summary className="cursor-pointer select-none px-2 py-1 text-sm text-ink">Columns to keep{keptColumns.length > 0 ? ` (${keptColumns.length})` : ''}</summary>
        <div className="flex flex-col gap-2 p-2">
          {previewColumns.length > 0 && (
            <div className="flex flex-col gap-1" role="group" aria-label="Preview columns">
              {previewColumns.map((c) => (
                <label key={c.field} className="flex items-center gap-2 text-sm text-ink">
                  <input
                    type="checkbox"
                    checked={keptColumns.includes(c.field)}
                    onChange={(e) => onPropertyChange('Columns', formatColumnList(e.target.checked ? [...keptColumns, c.field] : keptColumns.filter((n) => n !== c.field)))}
                  />
                  {c.header} <span className="font-mono text-xs text-ink-muted">{c.field}</span>
                </label>
              ))}
            </div>
          )}
          <label htmlFor={id('Columns')} className={labelClass}>
            Column names, one per line
          </label>
          <textarea id={id('Columns')} rows={3} spellCheck={false} className={`${fieldClass} font-mono`} value={props.Columns ?? ''} onChange={(e) => onPropertyChange('Columns', e.target.value)} />
          <p className={helpClass}>Leave empty to keep every column.</p>
        </div>
      </details>

      <div className="flex flex-col gap-2" data-testid="read-table-rows">
        <GroupTitle>Rows</GroupTitle>
        <div className="flex flex-col gap-1">
          <label htmlFor={id('MaxRows')} className={labelClass}>
            Max rows
          </label>
          <input id={id('MaxRows')} type="number" min={1} max={500} className={fieldClass} value={maxRowsText === '' ? '500' : maxRowsText} onChange={(e) => onPropertyChange('MaxRows', e.target.value)} />
          <p className={helpClass}>A For Each step loops at most 500 items.</p>
          {maxProblem && (
            <p className={errorClass} role="alert">
              {maxProblem}
            </p>
          )}
        </div>
        {sentenceRadios('IfMoreRows', 'If there are more rows', [
          ['fail', 'Stop with an error'],
          ['takeFirst', 'Take the first rows and mark the result truncated'],
        ])}
        {sentenceRadios('OnBadRow', 'If a row has a problem', [
          ['fail', 'Stop with an error'],
          ['skip', 'Skip the row and list it in the result'],
        ])}
        <label className="flex items-center gap-2 text-sm text-ink">
          <input type="checkbox" checked={skipEmpty} onChange={(e) => onPropertyChange('SkipEmptyRows', e.target.checked ? 'true' : 'false')} />
          Skip empty rows
        </label>
      </div>

      <div className="flex flex-col gap-1 rounded-sm border border-line bg-surface-2 p-2" data-testid="read-table-output-info">
        <GroupTitle>Rows output</GroupTitle>
        <p className="text-xs text-ink">
          Rows are in <code className="font-mono">rows</code>. In a For Each after this step, set Path to <code className="font-mono">rows</code> and use <code className="font-mono">{'{{item.<column>}}'}</code>;{' '}
          <code className="font-mono">{'{{item._row}}'}</code> is the row number in the file.
        </p>
        {previewColumns.length > 0 && (
          <ul className="flex flex-col gap-0.5" data-testid="read-table-output-columns">
            {previewColumns.map((c) => {
              const binding = `{{item.${c.field}}}`;
              return (
                <li key={c.field} className="flex items-center justify-between gap-2 text-xs text-ink">
                  <span>
                    {c.header} → <span className="font-mono">{binding}</span> <span className="text-ink-muted">({c.type})</span>
                  </span>
                  <button type="button" className="btn-secondary btn-sm" aria-label={`Copy ${binding}`} onClick={() => copyBinding(binding)}>
                    <IconCopy size={12} /> {copied === binding ? 'Copied' : 'Copy'}
                  </button>
                </li>
              );
            })}
          </ul>
        )}
      </div>

      {canShowPreview && (
        <TablePreviewPanel
          client={previewClient!}
          projectId={projectId!}
          buildOptions={(overrides) => buildPreviewOptions(props, overrides)}
          onResult={setPreview}
          onSheetPick={(sheet) => onPropertyChange('Sheet', sheet)}
        />
      )}
    </div>
  );
}
