// File: FieldsMappingEditor.tsx
// The "Fields" list of the work queue steps (build-queue-dispatch): name and value rows that are saved as the JSON mapping the Agent Runner evaluates like an agent's input
// mapping. Used for Add to work queue's Fields (the item's content) and the End step's "Result for the work queue item". A value may hold bindings (Insert binding on each row).
// "Edit as JSON" shows the same text for anything rows cannot express (a nested or non-text value); rows are unavailable while the text is not a JSON object whose values are text.
// Inline errors sit under the list: "Add at least one field." (when required), the name rule, and a repeated name.

import { useRef, useState, type ChangeEvent } from 'react';
import { Button } from '@/shared/ui';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { fieldsMappingProblems, readFieldRows, writeFieldRows, type FieldRow } from '../../domain/nodeTypes/queueFields';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { BindingPicker } from './BindingPicker';
import { useSyncedRows } from './useSyncedRows';

/** Props for the fields editor. */
export interface FieldsMappingEditorProps {
  readonly node: GraphNode;
  /** The property key this editor writes (Content or Result). */
  readonly propertyKey: string;
  readonly title: string;
  readonly description?: string;
  /** True when at least one field is required (the error "Add at least one field." shows while there is none). */
  readonly requireOne: boolean;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly contracts?: AgentContracts;
}

const INPUT_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink font-mono min-w-0';

/**
 * Renders the fields rows (or the JSON text).
 * @param props See {@link FieldsMappingEditorProps}.
 * @remarks
 * Steps:
 * 1. Keep the rows in local state, written to the property as a JSON mapping on every change (a row with no name is not saved).
 * 2. Each row has a name, a value (with Insert binding) and Remove; "Add field" appends an empty row.
 * 3. When the stored text is not a JSON object of text values, show only the JSON view with the reason; "Edit as JSON" toggles it otherwise.
 * 4. Show the problems under the list (required, name rule, repeated name).
 */
export function FieldsMappingEditor({ node, propertyKey, title, description, requireOne, onPropertyChange, graph, registry, assets, contracts }: FieldsMappingEditorProps) {
  const text = node.properties[propertyKey] ?? '';
  const readable = readFieldRows(text);
  const { rows, update } = useSyncedRows<FieldRow>(text, (t) => { const r = readFieldRows(t); return r.ok ? r.rows : null; }, writeFieldRows);
  const [asJson, setAsJson] = useState(false);
  const jsonRef = useRef<HTMLTextAreaElement | null>(null);
  const base = `prop-${node.nodeId}-${propertyKey}`;
  const showJson = asJson || !readable.ok;
  const problems = fieldsMappingProblems(text, requireOne);
  // A row that is still blank is not in the saved text, so the problems (read from the saved text) include "Add at least one field." while only blank rows exist.
  const change = (next: FieldRow[]) => onPropertyChange(propertyKey, update(next));

  /** Inserts a binding into the JSON text at the caret. */
  const insertIntoJson = (insert: string) => {
    const el = jsonRef.current;
    const start = el?.selectionStart ?? text.length;
    const end = el?.selectionEnd ?? text.length;
    onPropertyChange(propertyKey, text.slice(0, start) + insert + text.slice(end));
  };

  return (
    <div className="flex flex-col gap-2" data-testid={`fields-editor-${propertyKey}`}>
      <div className="flex items-center justify-between gap-2">
        <span className="text-xs font-semibold uppercase tracking-wide text-ink-muted" id={`${base}-title`}>
          {title}
          {requireOne && <span className="text-danger"> *</span>}
        </span>
        <button type="button" className="btn-secondary btn-sm" disabled={!readable.ok} aria-pressed={showJson} onClick={() => setAsJson((v) => !v)}>
          {showJson ? 'Edit as fields' : 'Edit as JSON'}
        </button>
      </div>

      {showJson ? (
        <div className="flex flex-col gap-1">
          {!readable.ok && text.trim() !== '' && (
            <p className="text-xs text-ink-muted" data-testid={`fields-json-reason-${propertyKey}`}>
              {readable.error}
            </p>
          )}
          <label htmlFor={base} className="text-xs text-ink-soft">
            {title} as JSON
          </label>
          <textarea id={base} ref={jsonRef} className={INPUT_CLASS} rows={6} spellCheck={false} value={text} onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onPropertyChange(propertyKey, e.target.value)} />
          {graph && registry && <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={base} onInsert={insertIntoJson} />}
        </div>
      ) : (
        <div className="flex flex-col gap-2" role="group" aria-labelledby={`${base}-title`}>
          {rows.map((row, i) => (
            <div key={i} className="flex flex-col gap-1 rounded-sm border border-line p-2" data-testid={`${base}-row-${i}`}>
              <div className="grid grid-cols-[minmax(0,1fr)_minmax(0,1.6fr)_auto] items-center gap-2">
                <input
                  className={INPUT_CLASS}
                  aria-label={`${title}: field name ${i + 1}`}
                  spellCheck={false}
                  value={row.name}
                  onChange={(e) => change(rows.map((r, j) => (j === i ? { ...r, name: e.target.value } : r)))}
                />
                <input
                  id={`${base}-value-${i}`}
                  className={INPUT_CLASS}
                  aria-label={`${title}: value ${i + 1}`}
                  spellCheck={false}
                  value={row.value}
                  onChange={(e) => change(rows.map((r, j) => (j === i ? { ...r, value: e.target.value } : r)))}
                />
                <Button size="sm" aria-label={`Remove ${title} field ${i + 1}`} onClick={() => change(rows.filter((_, j) => j !== i))}>
                  Remove
                </Button>
              </div>
              {graph && registry && (
                <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={`${base}-value-${i}`} onInsert={(b) => change(rows.map((r, j) => (j === i ? { ...r, value: r.value + b } : r)))} />
              )}
            </div>
          ))}
          <div>
            <Button size="sm" onClick={() => change([...rows, { name: '', value: '' }])}>
              Add field
            </Button>
          </div>
        </div>
      )}

      {description && <p className="text-xs text-ink-muted">{description}</p>}
      {problems.map((p) => (
        <p key={p} className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid={`fields-problem-${propertyKey}`}>
          {p}
        </p>
      ))}
    </div>
  );
}
