// File: ReportingFieldsEditor.tsx
// The optional "Reporting fields" list of Add to work queue and the End step (build-queue-dispatch): each row has a name, a value (which may hold bindings) and a type
// (Text, Number, Date, Yes/No), saved as the JSON list [{"name","value","type"}] the Agent Runner reads. At most 30 fields (Add field is disabled at the limit), names of letters,
// digits and underscores. A value of the wrong type fails the step naming the field, never the value, so the type is chosen here. "Edit as JSON" shows the same text.

import { useRef, useState, type ChangeEvent } from 'react';
import { Button } from '@/shared/ui';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { MAX_REPORTING_FIELDS, REPORTING_FIELD_TYPES, readReportingFields, reportingFieldProblems, writeReportingFields, type ReportingFieldRow, type ReportingFieldType } from '../../domain/nodeTypes/queueFields';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { BindingPicker } from './BindingPicker';
import { useSyncedRows } from './useSyncedRows';

/** The property key both owners use for the list. */
export const REPORTING_FIELDS_KEY = 'ReportingFields';

/** Props for the reporting fields editor. */
export interface ReportingFieldsEditorProps {
  readonly node: GraphNode;
  readonly title: string;
  readonly description?: string;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly contracts?: AgentContracts;
}

const INPUT_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink font-mono min-w-0';
/** The Type select uses the shared native select look (field-select reserves the chevron gutter); no padding utility here, because px-* would remove that gutter and put the arrow over "Number". */
const SELECT_CLASS = 'field-select min-w-[7rem]';

/**
 * Renders the reporting field rows (or the JSON text).
 * @param props See {@link ReportingFieldsEditorProps}.
 * @remarks
 * Steps:
 * 1. Keep the rows in local state, written to ReportingFields as a JSON list on every change (a row with no name is not saved).
 * 2. Each row: name, value (with Insert binding), a Type select (Text, Number, Date, Yes/No) and Remove.
 * 3. "Add field" is disabled once 30 rows exist, and the limit is stated.
 * 4. Problems (limit, name rule, repeated name, missing value) show under the list; text the rows cannot show opens the JSON view with the reason.
 */
export function ReportingFieldsEditor({ node, title, description, onPropertyChange, graph, registry, assets, contracts }: ReportingFieldsEditorProps) {
  const text = node.properties[REPORTING_FIELDS_KEY] ?? '';
  const readable = readReportingFields(text);
  const { rows, update } = useSyncedRows<ReportingFieldRow>(text, (t) => { const r = readReportingFields(t); return r.ok ? r.rows : null; }, writeReportingFields);
  const [asJson, setAsJson] = useState(false);
  const jsonRef = useRef<HTMLTextAreaElement | null>(null);
  const base = `prop-${node.nodeId}-${REPORTING_FIELDS_KEY}`;
  const showJson = asJson || !readable.ok;
  const problems = readable.ok ? reportingFieldProblems(rows) : [readable.error];
  const atLimit = rows.length >= MAX_REPORTING_FIELDS;
  const change = (next: ReportingFieldRow[]) => onPropertyChange(REPORTING_FIELDS_KEY, update(next));

  /** Inserts a binding into the JSON text at the caret. */
  const insertIntoJson = (insert: string) => {
    const el = jsonRef.current;
    const start = el?.selectionStart ?? text.length;
    const end = el?.selectionEnd ?? text.length;
    onPropertyChange(REPORTING_FIELDS_KEY, text.slice(0, start) + insert + text.slice(end));
  };

  return (
    <div className="flex flex-col gap-2" data-testid="reporting-fields-editor">
      <div className="flex items-center justify-between gap-2">
        <span className="text-xs font-semibold uppercase tracking-wide text-ink-muted" id={`${base}-title`}>
          {title}
        </span>
        <button type="button" className="btn-secondary btn-sm" disabled={!readable.ok} aria-pressed={showJson} onClick={() => setAsJson((v) => !v)}>
          {showJson ? 'Edit as fields' : 'Edit as JSON'}
        </button>
      </div>

      {showJson ? (
        <div className="flex flex-col gap-1">
          <label htmlFor={base} className="text-xs text-ink-soft">
            {title} as JSON
          </label>
          <textarea id={base} ref={jsonRef} className={INPUT_CLASS} rows={6} spellCheck={false} value={text} onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onPropertyChange(REPORTING_FIELDS_KEY, e.target.value)} />
          {graph && registry && <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={base} onInsert={insertIntoJson} />}
        </div>
      ) : (
        <div className="flex flex-col gap-2" role="group" aria-labelledby={`${base}-title`}>
          {rows.map((row, i) => (
            <div key={i} className="flex flex-col gap-1 rounded-sm border border-line p-2" data-testid={`${base}-row-${i}`}>
              <div className="grid grid-cols-[minmax(0,1fr)_minmax(0,1.6fr)] gap-2">
                <input
                  className={INPUT_CLASS}
                  aria-label={`Reporting field ${i + 1}`}
                  spellCheck={false}
                  value={row.name}
                  onChange={(e) => change(rows.map((r, j) => (j === i ? { ...r, name: e.target.value } : r)))}
                />
                <input
                  id={`${base}-value-${i}`}
                  className={INPUT_CLASS}
                  aria-label={`Reporting value ${i + 1}`}
                  spellCheck={false}
                  value={row.value}
                  onChange={(e) => change(rows.map((r, j) => (j === i ? { ...r, value: e.target.value } : r)))}
                />
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <select
                  className={SELECT_CLASS}
                  aria-label={`Type ${i + 1}`}
                  value={row.type}
                  onChange={(e) => change(rows.map((r, j) => (j === i ? { ...r, type: e.target.value as ReportingFieldType } : r)))}
                >
                  {REPORTING_FIELD_TYPES.map((t) => (
                    <option key={t.value} value={t.value}>
                      {t.label}
                    </option>
                  ))}
                </select>
                {graph && registry && (
                  <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={`${base}-value-${i}`} onInsert={(b) => change(rows.map((r, j) => (j === i ? { ...r, value: r.value + b } : r)))} />
                )}
                <Button size="sm" aria-label={`Remove reporting field ${i + 1}`} onClick={() => change(rows.filter((_, j) => j !== i))}>
                  Remove
                </Button>
              </div>
            </div>
          ))}
          <div>
            <Button size="sm" disabled={atLimit} onClick={() => change([...rows, { name: '', value: '', type: 'text' }])}>
              Add field
            </Button>
          </div>
        </div>
      )}

      <p className="text-xs text-ink-muted">
        {description ?? ''} Types: Text (up to 400 characters), Number, Date, Yes/No. A typed field accepts text that reads as the type: a Number from text such as "12.5", "-3" or "1e3" (not NaN, Infinity or empty), Yes/No from true/false or yes/no in any case, a Date as before. A value that cannot be read fails the step naming the field, never the value. At most {MAX_REPORTING_FIELDS} fields. Secrets and long tokens are masked.
      </p>
      {atLimit && (
        <p className="text-xs text-ink-muted" data-testid="reporting-fields-limit">
          The limit of {MAX_REPORTING_FIELDS} fields is reached.
        </p>
      )}
      {problems.map((p) => (
        <p key={p} className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="reporting-fields-problem">
          {p}
        </p>
      ))}
    </div>
  );
}
