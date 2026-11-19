// File: AgentInputEditor.tsx
// The typed input editor of an agent.invoke node (build-agent-contracts, ADR 0002). When the pinned version declares an input
// schema it draws one row per input property (name, type, a star when required) where the author types a literal or picks a
// binding, and writes the InputBindings JSON object the server evaluates. "Edit as JSON" shows and edits that same text for
// anything the rows cannot express. A value that is exactly one binding keeps its JSON type at run time; "Optional" wraps it as
// {"$optional": "..."} so the field is left out when the path is missing. The server validates the bound input against the
// schema before the model is called, and again at promotion (AGENT_INPUT_MISMATCH).

import { useId, useRef, useState, type ChangeEvent } from 'react';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import { inputPropertiesOf, type AgentContracts } from '../../domain/dataMapping/agentContracts';
import { displayOf, readInputBindings, setInputField } from '../../domain/dataMapping/inputBindings';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { INPUT_BINDINGS_KEY } from '../../domain/nodeTypes/agentInvokeNodeType';
import { BindingPicker } from './BindingPicker';

/** Props for the typed input editor. */
export interface AgentInputEditorProps {
  readonly node: GraphNode;
  /** The pinned version's input schema text (the editor only renders for a version that has one). */
  readonly inputSchemaJson: string;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly contracts?: AgentContracts;
}

const INPUT_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/**
 * Renders the input rows (or the JSON text).
 *
 * Steps:
 * 1. Read the schema's top-level properties and the node's current InputBindings text.
 * 2. Rows view: one row per property. Typing writes just that field (an empty box removes it); a picked binding replaces the field's value; Optional wraps a text value.
 * 3. A key in InputBindings that the schema does not declare is listed so it is never silently kept: edit it in the JSON view.
 * 4. JSON view: the text itself, with a syntax message and a binding picker that inserts at the caret. The rows view is unavailable while the text is not a JSON object.
 */
export function AgentInputEditor({ node, inputSchemaJson, onPropertyChange, graph, registry, assets, contracts }: AgentInputEditorProps) {
  const properties = inputPropertiesOf(inputSchemaJson) ?? [];
  const text = node.properties[INPUT_BINDINGS_KEY] ?? '';
  const read = readInputBindings(text);
  const [asJson, setAsJson] = useState(false);
  const jsonRef = useRef<HTMLTextAreaElement | null>(null);
  const base = useId();
  const jsonId = `prop-${node.nodeId}-${INPUT_BINDINGS_KEY}`;
  const showJson = asJson || !read.ok;
  const declared = new Set(properties.map((p) => p.name));
  const undeclared = read.ok ? Object.keys(read.value).filter((k) => !declared.has(k)) : [];
  const order = properties.map((p) => p.name);

  /** Inserts a binding into the JSON text at the caret. */
  const insertIntoJson = (insert: string) => {
    const el = jsonRef.current;
    const start = el?.selectionStart ?? text.length;
    const end = el?.selectionEnd ?? text.length;
    onPropertyChange(INPUT_BINDINGS_KEY, text.slice(0, start) + insert + text.slice(end));
  };

  return (
    <div className="flex flex-col gap-2" data-testid="agent-input-editor">
      <div className="flex items-center justify-between gap-2">
        <h4 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Agent input</h4>
        <button type="button" className="btn-secondary btn-sm" disabled={!read.ok} aria-pressed={showJson} onClick={() => setAsJson((v) => !v)}>
          {showJson ? 'Edit as fields' : 'Edit as JSON'}
        </button>
      </div>
      <p className="text-xs text-ink-muted">This agent version takes typed input. Fill each field with a value or Insert binding; a binding on its own keeps its type.</p>

      {!read.ok && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="agent-input-json-error">
          {read.error}
        </p>
      )}

      {showJson ? (
        <div className="flex flex-col gap-1">
          <label htmlFor={jsonId} className="text-xs text-ink-soft">
            Input fields as JSON
          </label>
          <textarea
            id={jsonId}
            ref={jsonRef}
            className={`${INPUT_CLASS} font-mono`}
            rows={8}
            spellCheck={false}
            value={text}
            onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onPropertyChange(INPUT_BINDINGS_KEY, e.target.value)}
          />
          {graph && registry && <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={jsonId} onInsert={insertIntoJson} />}
        </div>
      ) : (
        properties.map((p) => {
          const id = `${base}-${p.name}`;
          const value = read.ok ? displayOf(read.value[p.name]) : { text: '', optional: false };
          const set = (raw: string, optional = value.optional) => onPropertyChange(INPUT_BINDINGS_KEY, setInputField(text, order, p.name, raw, p.type, optional));
          return (
            <div key={p.name} className="flex flex-col gap-1" data-testid={`agent-input-${p.name}`}>
              <label htmlFor={id} className="text-xs text-ink-soft">
                <span className="font-mono">{p.name}</span>
                {p.required && <span className="text-danger" aria-label="required"> *</span>} <span className="text-ink-muted">({p.type ?? 'any'})</span>
              </label>
              {p.enumValues && p.enumValues.length > 0 && !value.text.includes('{{') ? (
                <select id={id} className={INPUT_CLASS} value={value.text} onChange={(e: ChangeEvent<HTMLSelectElement>) => set(e.target.value)}>
                  <option value="">— not set —</option>
                  {value.text !== '' && !p.enumValues.map(String).includes(value.text) && <option value={value.text}>{value.text}</option>}
                  {p.enumValues.map((v) => (
                    <option key={String(v)} value={String(v)}>
                      {String(v)}
                    </option>
                  ))}
                </select>
              ) : (
                <input id={id} type="text" className={INPUT_CLASS} spellCheck={false} value={value.text} onChange={(e: ChangeEvent<HTMLInputElement>) => set(e.target.value)} />
              )}
              <div className="flex flex-wrap items-center gap-3">
                {graph && registry && <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={id} onInsert={(bindingText) => set(bindingText)} />}
                {!p.required && (
                  <label className="flex items-center gap-1 text-xs text-ink-soft">
                    <input type="checkbox" checked={value.optional} disabled={value.text === ''} onChange={(e) => set(value.text, e.target.checked)} />
                    Optional: leave out when missing
                  </label>
                )}
              </div>
              {p.description && <p className="text-xs text-ink-muted">{p.description}</p>}
            </div>
          );
        })
      )}

      {!showJson && undeclared.length > 0 && (
        <p className="text-xs px-2 py-1 rounded-sm bg-warning-tint text-warning" data-testid="agent-input-undeclared">
          InputBindings also sets {undeclared.join(', ')}, which this agent version does not declare. Check the JSON view.
        </p>
      )}
      {!showJson && properties.length === 0 && <p className="text-xs text-ink-muted">This input schema has no named properties to fill in.</p>}
    </div>
  );
}
