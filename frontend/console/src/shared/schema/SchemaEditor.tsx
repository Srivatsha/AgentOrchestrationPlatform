/**
 * File: SchemaEditor.tsx
 * The JSON Schema editor used for agent input and output schemas and for the Map Data node's output schema
 * (build-agent-contracts). Two views of one text: a simple property-list FORM (name, type, required, description, plus one level
 * of nesting) and a plain JSON editor, which is the escape hatch for anything the form cannot say. The form round-trips to JSON
 * Schema (`schemaForm.ts`); when the text uses something the form cannot show it says so and stays on the JSON view, never
 * dropping anything. JSON syntax is checked as you type; server problems (code, path, message) are listed under the editor.
 * `disabled` makes it read-only (a Published version).
 * Hand-built on purpose: no schema-form library (the project avoids hard-to-replace dependencies).
 */
import { useEffect, useId, useRef, useState, type ChangeEvent, type ReactNode } from 'react';
import { Button } from '@/shared/ui';
import { newRow, NESTED_TYPES, PRIMITIVE_TYPES, rowProblems, rowsToSchemaText, schemaToRows, TOP_LEVEL_TYPES, type FieldRow, type FieldType, type ItemType } from './schemaForm';

/** One server-reported problem with a path (the shape of `ApiError.errors`). */
export interface SchemaProblem {
  readonly code: string;
  readonly path: string;
  readonly message: string;
}

/** A starting template the editor can load. */
export interface SchemaTemplate {
  readonly label: string;
  /** The schema as a JSON-serialisable object. */
  readonly schema: Readonly<Record<string, unknown>>;
}

/** Props of the editor. */
export interface SchemaEditorProps {
  /** The visible label, also the accessible name of the editor group. */
  readonly label: string;
  /** The schema text; empty means no schema. */
  readonly value: string;
  readonly onChange: (text: string) => void;
  /** Read-only (a Published version, or no permission). */
  readonly disabled?: boolean;
  /** Warn when the top level is not an object schema (an input schema must be one). */
  readonly requireObjectRoot?: boolean;
  /** Problems the server reported for this schema. */
  readonly serverErrors?: readonly SchemaProblem[];
  /** Help shown under the label (a ReactNode so it can hold emphasis). */
  readonly hint?: ReactNode;
  /** Example schemas offered as "Load example" buttons. */
  readonly templates?: readonly SchemaTemplate[];
  /** Prefix for element ids and test ids (for example `input-schema`). */
  readonly idPrefix: string;
}

const CELL = 'field-input';

/** Replaces the row with `key` by applying `patch`, searching nested rows too. */
function patchRow(rows: readonly FieldRow[], key: number, patch: Partial<FieldRow>): FieldRow[] {
  return rows.map((r) => (r.key === key ? { ...r, ...patch } : { ...r, children: patchRow(r.children, key, patch) }));
}

/** Removes the row with `key`, searching nested rows too. */
function dropRow(rows: readonly FieldRow[], key: number): FieldRow[] {
  return rows.filter((r) => r.key !== key).map((r) => ({ ...r, children: dropRow(r.children, key) }));
}

/** Appends a new empty row to the children of the row with `parentKey`. */
function addChild(rows: readonly FieldRow[], parentKey: number): FieldRow[] {
  return rows.map((r) => (r.key === parentKey ? { ...r, children: [...r.children, newRow()] } : { ...r, children: addChild(r.children, parentKey) }));
}

/**
 * The schema editor.
 * @param props The label, text, change callback and options.
 * @returns A group with a Form / JSON switch, the chosen view, syntax and server problems.
 * @remarks
 * Steps:
 * 1. Parse the text into form rows. When it parses to rows, the form is available; when it is valid JSON the form cannot show, or not JSON at all, only the JSON view is.
 * 2. Keep the rows in local state (so a row being typed, still without a name, is not lost) and re-read them whenever the text changes from outside (JSON edit, template).
 * 3. Every form edit writes the whole schema text back through `onChange`.
 * 4. Show a syntax message for text that is not JSON, a note when the top level is not an object (if required), repeated names, and the server's problems with their paths.
 */
export function SchemaEditor({ label, value, onChange, disabled = false, requireObjectRoot = false, serverErrors = [], hint, templates = [], idPrefix }: SchemaEditorProps) {
  const base = useId();
  const model = schemaToRows(value);
  const formAvailable = model.kind === 'rows';
  const [view, setView] = useState<'form' | 'json'>(model.kind === 'rows' ? 'form' : 'json');
  const [rows, setRows] = useState<readonly FieldRow[]>(model.kind === 'rows' ? model.rows : []);
  const lastEmitted = useRef(value);

  useEffect(() => {
    if (value === lastEmitted.current) return;
    lastEmitted.current = value;
    const next = schemaToRows(value);
    if (next.kind === 'rows') setRows(next.rows);
  }, [value]);

  /** Applies a row change locally and writes the schema text. */
  const commit = (next: readonly FieldRow[]) => {
    setRows(next);
    const text = rowsToSchemaText(next);
    lastEmitted.current = text;
    onChange(text);
  };

  const showJson = view === 'json' || !formAvailable;
  const problems = formAvailable ? rowProblems(rows) : [];
  let rootNote: string | null = null;
  if (requireObjectRoot && value.trim() !== '' && model.kind !== 'invalid') {
    try {
      const parsed: unknown = JSON.parse(value);
      if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed) || (parsed as Record<string, unknown>)['type'] !== 'object') rootNote = 'The top level of an input schema must be an object schema ("type": "object").';
    } catch {
      rootNote = null;
    }
  }

  /** Renders a list of rows at one nesting level. */
  const renderRows = (list: readonly FieldRow[], nested: boolean): ReactNode =>
    list.map((r) => {
      const types: readonly FieldType[] = nested ? NESTED_TYPES : TOP_LEVEL_TYPES;
      const itemTypes: readonly ItemType[] = nested ? PRIMITIVE_TYPES : [...PRIMITIVE_TYPES, 'object'];
      const holdsChildren = r.type === 'object' || (r.type === 'array' && r.itemType === 'object');
      return (
        <li key={r.key} className="flex flex-col gap-1 rounded-sm border border-line bg-surface p-2" data-testid={`${idPrefix}-row`}>
          <div className="flex flex-wrap items-end gap-2">
            <div className="min-w-32 flex-1">
              <label className="field-label" htmlFor={`${base}-n-${r.key}`}>
                Name
              </label>
              <input id={`${base}-n-${r.key}`} className={CELL} value={r.name} disabled={disabled} spellCheck={false} onChange={(e: ChangeEvent<HTMLInputElement>) => commit(patchRow(rows, r.key, { name: e.target.value }))} />
            </div>
            <div>
              <label className="field-label" htmlFor={`${base}-t-${r.key}`}>
                Type
              </label>
              <select
                id={`${base}-t-${r.key}`}
                className={CELL}
                value={r.type}
                disabled={disabled}
                onChange={(e: ChangeEvent<HTMLSelectElement>) => {
                  const type = e.target.value as FieldType;
                  commit(patchRow(rows, r.key, { type, children: type === 'object' || (type === 'array' && r.itemType === 'object') ? r.children : [] }));
                }}
              >
                {types.map((t) => (
                  <option key={t} value={t}>
                    {t}
                  </option>
                ))}
              </select>
            </div>
            {r.type === 'array' && (
              <div>
                <label className="field-label" htmlFor={`${base}-i-${r.key}`}>
                  Items
                </label>
                <select
                  id={`${base}-i-${r.key}`}
                  className={CELL}
                  value={r.itemType}
                  disabled={disabled}
                  onChange={(e: ChangeEvent<HTMLSelectElement>) => {
                    const itemType = e.target.value as ItemType;
                    commit(patchRow(rows, r.key, { itemType, children: itemType === 'object' ? r.children : [] }));
                  }}
                >
                  {itemTypes.map((t) => (
                    <option key={t} value={t}>
                      {t}
                    </option>
                  ))}
                </select>
              </div>
            )}
            <label className="flex items-center gap-1 pb-1 text-sm text-ink">
              <input type="checkbox" checked={r.required} disabled={disabled} onChange={(e) => commit(patchRow(rows, r.key, { required: e.target.checked }))} />
              Required
            </label>
            {!disabled && (
              <Button size="sm" variant="danger-text" aria-label={`Remove ${r.name || 'this field'}`} onClick={() => commit(dropRow(rows, r.key))}>
                Remove
              </Button>
            )}
          </div>
          <div>
            <label className="field-label" htmlFor={`${base}-d-${r.key}`}>
              Description (shown to the model)
            </label>
            <input id={`${base}-d-${r.key}`} className={CELL} value={r.description} disabled={disabled} onChange={(e: ChangeEvent<HTMLInputElement>) => commit(patchRow(rows, r.key, { description: e.target.value }))} />
          </div>
          {holdsChildren && (
            <div className="ml-3 flex flex-col gap-1 border-l border-line pl-3">
              <p className="text-xs text-ink-soft">{r.type === 'object' ? `Fields of ${r.name || 'this object'}` : `Fields of each item in ${r.name || 'this list'}`}</p>
              <ul className="flex flex-col gap-1">{renderRows(r.children, true)}</ul>
              {!disabled && (
                <div>
                  <Button size="sm" onClick={() => commit(addChild(rows, r.key))}>
                    Add a nested field
                  </Button>
                </div>
              )}
            </div>
          )}
        </li>
      );
    });

  return (
    <fieldset className="flex flex-col gap-2" data-testid={`${idPrefix}-editor`}>
      <legend className="field-label">{label}</legend>
      {hint && <div className="text-xs text-ink-muted">{hint}</div>}

      <div className="flex flex-wrap items-center gap-2">
        <div role="group" aria-label={`${label} view`} className="flex gap-1">
          <Button size="sm" aria-pressed={!showJson} disabled={!formAvailable} onClick={() => setView('form')}>
            Form
          </Button>
          <Button size="sm" aria-pressed={showJson} onClick={() => setView('json')}>
            JSON
          </Button>
        </div>
        {!disabled &&
          templates.map((t) => (
            <Button
              key={t.label}
              size="sm"
              onClick={() => {
                const text = JSON.stringify(t.schema, null, 2);
                lastEmitted.current = '';
                onChange(text);
              }}
            >
              {`Load example: ${t.label}`}
            </Button>
          ))}
        {!disabled && value.trim() !== '' && (
          <Button size="sm" variant="danger-text" onClick={() => onChange('')}>
            Clear schema
          </Button>
        )}
      </div>

      {!formAvailable && model.kind === 'unsupported' && (
        <p className="text-xs text-ink-soft" data-testid={`${idPrefix}-unsupported`}>
          The form cannot show this schema ({model.reason}), so it is edited as JSON. Nothing is lost.
        </p>
      )}
      {model.kind === 'invalid' && (
        <p className="text-xs rounded-sm bg-danger-tint px-2 py-1 text-danger" role="alert" data-testid={`${idPrefix}-syntax`}>
          {model.error}
        </p>
      )}
      {rootNote && (
        <p className="text-xs rounded-sm bg-warning-tint px-2 py-1 text-warning" data-testid={`${idPrefix}-root`}>
          {rootNote}
        </p>
      )}

      {showJson ? (
        <textarea
          aria-label={`${label} as JSON`}
          className="field-input font-mono"
          rows={12}
          spellCheck={false}
          value={value}
          disabled={disabled}
          placeholder="No schema: the agent works with plain text."
          onChange={(e: ChangeEvent<HTMLTextAreaElement>) => {
            lastEmitted.current = e.target.value;
            onChange(e.target.value);
            const next = schemaToRows(e.target.value);
            if (next.kind === 'rows') setRows(next.rows);
          }}
        />
      ) : (
        <div className="flex flex-col gap-2">
          {rows.length === 0 && <p className="text-sm text-ink-soft">No fields. {disabled ? 'This version has no schema.' : 'Add a field to declare a schema, or leave empty for plain text.'}</p>}
          <ul className="flex flex-col gap-2">{renderRows(rows, false)}</ul>
          {!disabled && (
            <div>
              <Button size="sm" onClick={() => commit([...rows, newRow()])}>
                Add a field
              </Button>
            </div>
          )}
          {problems.length > 0 && (
            <ul className="list-disc pl-5 text-xs text-warning" data-testid={`${idPrefix}-form-problems`}>
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          )}
        </div>
      )}

      {serverErrors.length > 0 && (
        <ul className="flex flex-col gap-1" role="alert" data-testid={`${idPrefix}-server-errors`}>
          {serverErrors.map((e, i) => (
            <li key={`${e.code}-${e.path}-${i}`} className="rounded-sm bg-danger-tint px-2 py-1 text-xs text-danger">
              <span className="font-mono">{e.path || '$'}</span>: {e.message} <span className="text-ink-muted">({e.code})</span>
            </li>
          ))}
        </ul>
      )}
    </fieldset>
  );
}
