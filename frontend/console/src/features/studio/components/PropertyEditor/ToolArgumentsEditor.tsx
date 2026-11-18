// File: ToolArgumentsEditor.tsx
// The Arguments control of a tool.run node (build-run-tool-step). It reads the pinned tool version through the injected
// IToolCatalogClient, generates one field per input of the tool's input schema (text, number, true/false and choice fields),
// and writes each back into the node's Arguments lines (`name = value`, the transform.set syntax) so the stored text is exactly
// what the server evaluates. Every field has an "Insert binding" picker, so a value can come from workflow input, an earlier
// step or an asset; a value that is a single binding keeps its type at run time. A parameter the tool fixes is not offered
// (the server refuses an override). The lines text stays editable below, for inputs the form cannot draw (objects, arrays),
// and states plainly when a line names something the tool does not take, when a required input has no value, and when the
// version cannot be read. Without a pinned version it only shows the lines text.

import { useEffect, useRef, useState, type ChangeEvent } from 'react';
import type { AssetSummary } from '../../../api/IAssetClient';
import { ApiError } from '../../../api/errors';
import type { IToolCatalogClient, ToolVersionDefinition } from '../../../api/IToolCatalogClient';
import { fixedNamesOf, getArgumentValue, MAX_TOOL_ARGUMENTS, setArgumentValue, toolArgumentFieldsOf, type ToolArgumentField } from '../../domain/dataMapping/toolArguments';
import { parseTransformFields } from '../../domain/dataMapping/transformFields';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { TOOL_ARGUMENTS_KEY, TOOL_VERSION_ID_KEY } from '../../domain/nodeTypes/toolRunNodeType';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { BindingPicker } from './BindingPicker';

/** Props for the arguments editor. */
export interface ToolArgumentsEditorProps {
  readonly node: GraphNode;
  readonly toolCatalog: IToolCatalogClient;
  readonly onPropertyChange: (key: string, value: string) => void;
  /** With the graph and registry each field offers an "Insert binding" picker; without them the fields are plain. */
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
}

/** The pinned version read: in flight, found, missing or failed. */
type VersionLoad = { readonly status: 'idle' | 'loading' | 'missing' | 'error' } | { readonly status: 'ready'; readonly version: ToolVersionDefinition };

const INPUT_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/** True when a value is a `{{ binding }}` (or holds one), which a select cannot show as one of its options. */
function hasBinding(value: string): boolean {
  return /\{\{.*\}\}/.test(value);
}

/**
 * One generated argument field.
 * @param props The field, its current value, the node id (for ids), a change callback, and the binding-picker inputs.
 * @returns A labelled control (text box, choice or true/false select) with an optional Insert binding picker.
 * @remarks Steps: choice and true/false fields are selects, with an extra option showing a bound or unknown value so it is never silently dropped; text and number fields are text boxes (a number box could not hold a binding); the picker appends to the value, or replaces a select's value.
 */
function ArgumentField({ field, value, nodeId, onChange, graph, registry, assets }: { field: ToolArgumentField; value: string; nodeId: string; onChange: (value: string) => void; graph?: WorkflowGraph; registry?: NodeTypeRegistry; assets?: readonly AssetSummary[] }) {
  const id = `prop-${nodeId}-arg-${field.name}`;
  const options = field.kind === 'boolean' ? ['true', 'false'] : field.enumValues;
  const isSelect = field.kind === 'boolean' || field.kind === 'enum';
  const extra = isSelect && value !== '' && !options.includes(value);
  return (
    <div className="flex flex-col gap-1" data-testid={`tool-arg-${field.name}`}>
      <label htmlFor={id} className="text-xs text-ink-soft">
        <span className="font-mono">{field.name}</span>
        {field.required && <span className="text-danger"> *</span>}
      </label>
      {isSelect ? (
        <select id={id} className={INPUT_CLASS} value={value} onChange={(e: ChangeEvent<HTMLSelectElement>) => onChange(e.target.value)}>
          <option value="">— not set —</option>
          {extra && <option value={value}>{hasBinding(value) ? `Bound: ${value}` : `${value} (not an allowed value)`}</option>}
          {options.map((o) => (
            <option key={o} value={o}>
              {o}
            </option>
          ))}
        </select>
      ) : (
        <input id={id} type="text" inputMode={field.kind === 'number' ? 'decimal' : undefined} className={INPUT_CLASS} value={value} spellCheck={false} onChange={(e: ChangeEvent<HTMLInputElement>) => onChange(e.target.value)} />
      )}
      {graph && registry && (
        <BindingPicker graph={graph} registry={registry} nodeId={nodeId} assets={assets} describedBy={id} onInsert={(text) => onChange(isSelect || value === '' ? text : value + text)} />
      )}
      {field.description && <p className="text-xs text-ink-muted">{field.description}</p>}
    </div>
  );
}

/**
 * Renders the generated argument fields and the Arguments lines.
 *
 * Steps:
 * 1. Read the pinned version when ToolVersionId is set (again when it changes); say so when it is missing or cannot be read.
 * 2. Generate the fields from its input schema, minus the parameters the tool fixes; list any input the form cannot draw.
 * 3. Each field edit rewrites only its own line in the Arguments text (an empty value removes it), so comments and other lines survive.
 * 4. Show problems: a line naming something the tool does not take (or fixes), a required input without a value, and text that does not parse (more than 50 lines included).
 * 5. Always show the lines text below, editable, with its own binding picker.
 */
export function ToolArgumentsEditor({ node, toolCatalog, onPropertyChange, graph, registry, assets }: ToolArgumentsEditorProps) {
  const text = node.properties[TOOL_ARGUMENTS_KEY] ?? '';
  const versionId = (node.properties[TOOL_VERSION_ID_KEY] ?? '').trim();
  const [load, setLoad] = useState<VersionLoad>({ status: 'idle' });
  const linesRef = useRef<HTMLTextAreaElement | null>(null);
  const linesId = `prop-${node.nodeId}-${TOOL_ARGUMENTS_KEY}`;

  useEffect(() => {
    let cancelled = false;
    if (versionId === '') {
      setLoad({ status: 'idle' });
      return undefined;
    }
    setLoad({ status: 'loading' });
    toolCatalog
      .getToolVersion(versionId)
      .then((version) => {
        if (!cancelled) setLoad({ status: 'ready', version });
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setLoad({ status: err instanceof ApiError && err.kind === 'not-found' ? 'missing' : 'error' });
      });
    return () => {
      cancelled = true;
    };
  }, [toolCatalog, versionId]);

  const generated = load.status === 'ready' ? toolArgumentFieldsOf(load.version.inputSchemaJson, load.version.fixedParametersJson) : null;
  const fixed = load.status === 'ready' ? fixedNamesOf(load.version.fixedParametersJson) : [];
  const parsed = parseTransformFields(text);

  const problems: string[] = [];
  if (parsed.error !== null) problems.push(parsed.error);
  if (generated && parsed.error === null) {
    for (const f of parsed.fields) {
      if (fixed.includes(f.name)) problems.push(`"${f.name}" is fixed by the tool and cannot be set here.`);
      else if (!generated.declared.includes(f.name)) problems.push(`"${f.name}" is not an input of this tool version.`);
    }
    for (const f of generated.fields) if (f.required && getArgumentValue(text, f.name) === '') problems.push(`Required input "${f.name}" has no value.`);
  }

  /** Inserts a binding into the lines text at the caret. */
  const insertIntoLines = (insert: string) => {
    const el = linesRef.current;
    const start = el?.selectionStart ?? text.length;
    const end = el?.selectionEnd ?? text.length;
    onPropertyChange(TOOL_ARGUMENTS_KEY, text.slice(0, start) + insert + text.slice(end));
  };

  return (
    <div className="flex flex-col gap-2" data-testid="tool-arguments-editor">
      <h4 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Arguments (optional)</h4>
      {versionId === '' && <p className="text-xs text-ink-muted">Pin a tool version (under Config below) to see the inputs it takes.</p>}
      {load.status === 'loading' && (
        <p className="text-xs text-ink-muted" role="status">
          Loading the tool&apos;s inputs…
        </p>
      )}
      {load.status === 'missing' && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="tool-arguments-missing">
          The pinned version was not found, so its inputs cannot be shown. You can still edit the lines below.
        </p>
      )}
      {load.status === 'error' && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="tool-arguments-error">
          The tool&apos;s inputs could not be read. You can still edit the lines below.
        </p>
      )}
      {generated && generated.fields.length === 0 && generated.unsupported.length === 0 && <p className="text-xs text-ink-muted">This tool takes no inputs you can set.</p>}
      {generated?.fields.map((f) => (
        <ArgumentField key={f.name} field={f} value={getArgumentValue(text, f.name)} nodeId={node.nodeId} onChange={(v) => onPropertyChange(TOOL_ARGUMENTS_KEY, setArgumentValue(text, f.name, v))} graph={graph} registry={registry} assets={assets} />
      ))}
      {generated && generated.unsupported.length > 0 && (
        <p className="text-xs text-ink-muted" data-testid="tool-arguments-unsupported">
          The form cannot show {generated.unsupported.join(', ')} (an object or list). Set it in the lines below.
        </p>
      )}
      {fixed.length > 0 && (
        <p className="text-xs text-ink-muted" data-testid="tool-arguments-fixed">
          Fixed by the tool, not settable here: {fixed.join(', ')}.
        </p>
      )}
      {problems.length > 0 && (
        <ul className="flex flex-col gap-1" role="alert" data-testid="tool-arguments-problems">
          {problems.map((p) => (
            <li key={p} className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger">
              {p}
            </li>
          ))}
        </ul>
      )}

      <div className="flex flex-col gap-1">
        <label htmlFor={linesId} className="text-xs text-ink-soft">
          Arguments as lines
        </label>
        <textarea
          id={linesId}
          ref={linesRef}
          className={INPUT_CLASS}
          rows={4}
          spellCheck={false}
          value={text}
          onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onPropertyChange(TOOL_ARGUMENTS_KEY, e.target.value)}
        />
        {graph && registry && <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} describedBy={linesId} onInsert={insertIntoLines} />}
        <p className="text-xs text-ink-muted">One &quot;name = value&quot; per line, at most {MAX_TOOL_ARGUMENTS}. A value that is a single binding keeps its type; a plain number, true or false keeps its type; anything else is text.</p>
      </div>
    </div>
  );
}
