/**
 * File: SchemaEditor.tsx
 * The schema editor used for agent input and output schemas and for the Map Data node's output schema (build-agent-contracts,
 * reworked by build-console-polish). The main view is a FIELD LIST: one row per field with name, type, required and a description,
 * and under "More options" the allowed values, pattern, length and number limits, "may be empty", "refuse other fields", with nested
 * fields to any depth. Every starter template's schema opens in it; anything it does not edit (`format`, `minItems`, `$ref`, ...)
 * is kept as written and listed, never dropped (`schemaForm.ts`). A plain JSON text view of the same text is the escape hatch: by
 * default a Form / JSON switch sits above the list (Map Data node); the agent editor passes `jsonToggle={false}` and offers the
 * JSON text under Advanced through `SchemaJsonField`, which edits the same value, so switching loses nothing. A schema the list
 * cannot show at all (not an object schema, or not made of schema objects) opens as JSON with a plain explanation. JSON syntax is
 * checked as you type; server problems (code, path, message) are listed under the editor. `disabled` makes it read-only.
 * Hand-built on purpose: no schema-form library (the project avoids hard-to-replace dependencies).
 */
import { useEffect, useId, useRef, useState, type ChangeEvent, type ReactNode } from 'react';
import { Button } from '@/shared/ui';
import {
  EMPTY_ROOT,
  FIELD_TYPES,
  ITEM_TYPES,
  keptKeywords,
  newRow,
  rowProblems,
  rowsToSchemaText,
  ruleLabels,
  schemaToRows,
  type FieldRow,
  type FieldType,
  type ItemType,
  type RootMeta,
} from './schemaForm';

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
  /** Called whenever the list's own problems (repeated or reserved names, limits that are not numbers) change, so a form can refuse to save; an empty list means none. */
  readonly onRowProblems?: (problems: string[]) => void;
  /** Problems the server reported for this schema. */
  readonly serverErrors?: readonly SchemaProblem[];
  /** Help shown under the label (a ReactNode so it can hold emphasis). */
  readonly hint?: ReactNode;
  /** Example schemas offered as "Load example" buttons. */
  readonly templates?: readonly SchemaTemplate[];
  /** Prefix for element ids and test ids (for example `input-schema`). */
  readonly idPrefix: string;
  /** Show the Form / JSON switch (default true). The agent editor turns it off and puts the JSON text under Advanced. */
  readonly jsonToggle?: boolean;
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

/** Callbacks and flags shared by every row of one editor. */
interface RowContext {
  readonly base: string;
  readonly idPrefix: string;
  readonly disabled: boolean;
  /** Applies a patch to the row with the key. */
  readonly patch: (key: number, patch: Partial<FieldRow>) => void;
  readonly remove: (key: number) => void;
  readonly addNested: (key: number) => void;
}

/** True when a row's type or item type holds nested fields. */
function holdsChildren(r: FieldRow): boolean {
  return r.type === 'object' || (r.type === 'array' && r.itemType === 'object');
}

/**
 * One field row, with its nested rows.
 * @param props The row, the shared context and whether it is nested.
 * @returns A list item: name, type, required and remove; the description; "More options" (allowed values, limits, null, closed, kept keywords); nested fields.
 * @remarks
 * Steps:
 * 1. Show the always-needed controls (name, type, items type for a list, required, remove) and the description.
 * 2. Under "More options" show only what suits the row's type: allowed values and text or number limits, "may be empty", "refuse other fields" for objects.
 * 3. List the keywords kept as written so the author knows they are still there.
 * 4. For an object, or a list of objects, render its nested rows and an "Add a nested field" button.
 */
function FieldRowView({ row: r, ctx, nested }: { row: FieldRow; ctx: RowContext; nested: boolean }) {
  const { base, idPrefix, disabled, patch } = ctx;
  const id = (p: string) => `${base}-${p}-${r.key}`;
  const rules = ruleLabels(r);
  const kept = keptKeywords(r);
  const numeric = r.type === 'number' || r.type === 'integer';
  const canEnum = r.type === 'string' || numeric;
  const values = r.enumValues ?? [];
  const setValues = (next: readonly string[]) => patch(r.key, { enumValues: next.length > 0 ? next : null });
  const summary = [...rules, ...(kept.length > 0 ? ['kept as written'] : [])];
  return (
    <li className={`flex flex-col gap-2 rounded-md border border-line p-3 ${nested ? 'bg-bg' : 'bg-surface-2'}`} data-testid={`${idPrefix}-row`}>
      <div className="flex flex-wrap items-end gap-2">
        <div className="min-w-32 flex-1">
          <label className="field-label" htmlFor={id('n')}>
            Name
          </label>
          <input id={id('n')} className={CELL} value={r.name} disabled={disabled} spellCheck={false} onChange={(e: ChangeEvent<HTMLInputElement>) => patch(r.key, { name: e.target.value })} />
        </div>
        <div>
          <label className="field-label" htmlFor={id('t')}>
            Type
          </label>
          <select
            id={id('t')}
            className={CELL}
            value={r.type}
            disabled={disabled}
            onChange={(e: ChangeEvent<HTMLSelectElement>) => {
              const type = e.target.value as FieldType;
              patch(r.key, { type, hasItems: type === 'array' ? true : r.hasItems, children: type === 'object' || (type === 'array' && r.itemType === 'object') ? r.children : [] });
            }}
          >
            {FIELD_TYPES.map((t) => (
              <option key={t} value={t}>
                {t}
              </option>
            ))}
          </select>
        </div>
        {r.type === 'array' && (
          <div>
            <label className="field-label" htmlFor={id('i')}>
              Items
            </label>
            <select
              id={id('i')}
              className={CELL}
              value={r.itemType}
              disabled={disabled}
              onChange={(e: ChangeEvent<HTMLSelectElement>) => {
                const itemType = e.target.value as ItemType;
                patch(r.key, { itemType, hasItems: true, children: itemType === 'object' ? r.children : [] });
              }}
            >
              {ITEM_TYPES.map((t) => (
                <option key={t} value={t}>
                  {t}
                </option>
              ))}
            </select>
          </div>
        )}
        <label className="flex items-center gap-1 pb-1.5 text-sm text-ink">
          <input type="checkbox" checked={r.required} disabled={disabled} onChange={(e) => patch(r.key, { required: e.target.checked })} />
          Required
        </label>
        {!disabled && (
          <Button size="sm" variant="danger-text" aria-label={`Remove ${r.name || 'this field'}`} onClick={() => ctx.remove(r.key)}>
            Remove
          </Button>
        )}
      </div>
      <div>
        <label className="field-label" htmlFor={id('d')}>
          Description (the model reads this)
        </label>
        <input id={id('d')} className={CELL} value={r.description} disabled={disabled} onChange={(e: ChangeEvent<HTMLInputElement>) => patch(r.key, { description: e.target.value })} />
      </div>

      <details className="rounded-sm border border-line bg-bg" open={rules.length > 0 ? true : undefined}>
        <summary className="cursor-pointer select-none px-2 py-1 text-xs font-medium text-ink-soft">
          More options{summary.length > 0 ? `: ${summary.join(', ')}` : ''}
        </summary>
        <div className="flex flex-col gap-3 px-2 pb-2 pt-1">
          <label className="flex items-center gap-1 text-sm text-ink">
            <input type="checkbox" checked={r.nullable} disabled={disabled || r.type === 'any'} onChange={(e) => patch(r.key, { nullable: e.target.checked })} />
            May be empty (null)
          </label>
          {canEnum && (
            <fieldset className="flex flex-col gap-1" disabled={disabled}>
              <legend className="field-label">Allowed values</legend>
              {values.length === 0 && <p className="text-xs text-ink-soft">Any value is allowed. Add values to limit the choice.</p>}
              {values.map((v, i) => (
                <div key={i} className="flex items-center gap-2">
                  <input aria-label={`Allowed value ${i + 1}`} className={CELL} value={v} spellCheck={false} onChange={(e) => setValues(values.map((x, j) => (j === i ? e.target.value : x)))} />
                  {!disabled && (
                    <Button size="sm" variant="danger-text" aria-label={`Remove allowed value ${i + 1}`} onClick={() => setValues(values.filter((_, j) => j !== i))}>
                      Remove
                    </Button>
                  )}
                </div>
              ))}
              {!disabled && (
                <div>
                  <Button size="sm" onClick={() => patch(r.key, { enumValues: [...values, ''] })}>
                    Add an allowed value
                  </Button>
                </div>
              )}
            </fieldset>
          )}
          {r.type === 'string' && (
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
              <div className="sm:col-span-3">
                <label className="field-label" htmlFor={id('p')}>
                  Pattern
                </label>
                <input id={id('p')} className={`${CELL} font-mono`} value={r.pattern} disabled={disabled} spellCheck={false} onChange={(e) => patch(r.key, { pattern: e.target.value })} />
              </div>
              <div>
                <label className="field-label" htmlFor={id('lo')}>
                  Shortest length
                </label>
                <input id={id('lo')} className={CELL} inputMode="numeric" value={r.minLength} disabled={disabled} onChange={(e) => patch(r.key, { minLength: e.target.value })} />
              </div>
              <div>
                <label className="field-label" htmlFor={id('hi')}>
                  Longest length
                </label>
                <input id={id('hi')} className={CELL} inputMode="numeric" value={r.maxLength} disabled={disabled} onChange={(e) => patch(r.key, { maxLength: e.target.value })} />
              </div>
            </div>
          )}
          {numeric && (
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
              <div>
                <label className="field-label" htmlFor={id('mn')}>
                  Smallest value
                </label>
                <input id={id('mn')} className={CELL} inputMode="decimal" value={r.minimum} disabled={disabled} onChange={(e) => patch(r.key, { minimum: e.target.value })} />
              </div>
              <div>
                <label className="field-label" htmlFor={id('mx')}>
                  Largest value
                </label>
                <input id={id('mx')} className={CELL} inputMode="decimal" value={r.maximum} disabled={disabled} onChange={(e) => patch(r.key, { maximum: e.target.value })} />
              </div>
            </div>
          )}
          {r.type === 'object' && (
            <label className="flex items-center gap-1 text-sm text-ink">
              <input type="checkbox" checked={r.closed} disabled={disabled} onChange={(e) => patch(r.key, { closed: e.target.checked })} />
              Refuse fields that are not listed here
            </label>
          )}
          {r.type === 'array' && r.itemType === 'object' && (
            <label className="flex items-center gap-1 text-sm text-ink">
              <input type="checkbox" checked={r.itemClosed} disabled={disabled} onChange={(e) => patch(r.key, { itemClosed: e.target.checked })} />
              Refuse fields that are not listed in each item
            </label>
          )}
          {kept.length > 0 && (
            <p className="text-xs text-ink-soft" data-testid={`${idPrefix}-kept`}>
              Also set, and kept as written: <span className="font-mono">{kept.join(', ')}</span>. Edit these under Advanced.
            </p>
          )}
        </div>
      </details>

      {holdsChildren(r) && (
        <div className="ml-3 flex flex-col gap-2 border-l-2 border-line pl-3">
          <p className="text-xs font-medium text-ink-soft">{r.type === 'object' ? `Fields of ${r.name || 'this object'}` : `Fields of each item in ${r.name || 'this list'}`}</p>
          <ul className="flex flex-col gap-2">
            {r.children.map((c) => (
              <FieldRowView key={c.key} row={c} ctx={ctx} nested />
            ))}
          </ul>
          {!disabled && (
            <div>
              <Button size="sm" onClick={() => ctx.addNested(r.key)}>
                Add a nested field
              </Button>
            </div>
          )}
        </div>
      )}
    </li>
  );
}

/** Separator used to compare lists of row problems by value (a control character that cannot appear in a problem sentence by accident). */
const SEP = String.fromCharCode(31);

/**
 * The schema editor.
 * @param props The label, text, change callback and options.
 * @returns A group with (optionally) a Form / JSON switch, the field list or the JSON text, syntax and server problems.
 * @remarks
 * Steps:
 * 1. Parse the text into rows and root settings. When it parses to rows, the list is available; when it is valid JSON the list cannot show, or not JSON at all, the JSON view is shown instead.
 * 2. Keep the rows in local state (so a row being typed, still without a name, is not lost) and re-read them whenever the text changes from outside (JSON edit under Advanced, template).
 * 3. Every list edit writes the whole schema text back through `onChange`.
 * 4. Show a syntax message for text that is not JSON, a note when the top level is not an object (if required), repeated names and bad limits, and the server's problems with their paths.
 */
export function SchemaEditor({ label, value, onChange, disabled = false, requireObjectRoot = false, serverErrors = [], hint, templates = [], idPrefix, jsonToggle = true, onRowProblems }: SchemaEditorProps) {
  const base = useId();
  const model = schemaToRows(value);
  const formAvailable = model.kind === 'rows';
  const [view, setView] = useState<'form' | 'json'>(model.kind === 'rows' ? 'form' : 'json');
  const [rows, setRows] = useState<readonly FieldRow[]>(model.kind === 'rows' ? model.rows : []);
  const [root, setRoot] = useState<RootMeta>(model.kind === 'rows' ? model.root : EMPTY_ROOT);
  const lastEmitted = useRef(value);

  useEffect(() => {
    if (value === lastEmitted.current) return;
    lastEmitted.current = value;
    const next = schemaToRows(value);
    if (next.kind === 'rows') {
      setRows(next.rows);
      setRoot(next.root);
    }
  }, [value]);

  /** Applies a row change locally and writes the schema text. */
  const commit = (next: readonly FieldRow[], nextRoot: RootMeta = root) => {
    setRows(next);
    setRoot(nextRoot);
    const text = rowsToSchemaText(next, nextRoot);
    lastEmitted.current = text;
    onChange(text);
  };

  const showJson = (jsonToggle && view === 'json') || !formAvailable;
  const problems = formAvailable ? rowProblems(rows) : [];
  const problemKey = problems.join(SEP);
  const reportRef = useRef(onRowProblems);
  reportRef.current = onRowProblems;
  useEffect(() => {
    reportRef.current?.(problemKey === '' ? [] : problemKey.split(SEP));
  }, [problemKey]);
  let rootNote: string | null = null;
  if (requireObjectRoot && value.trim() !== '' && model.kind !== 'invalid') {
    try {
      const parsed: unknown = JSON.parse(value);
      if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed) || (parsed as Record<string, unknown>)['type'] !== 'object') rootNote = 'The top level of an input schema must be an object schema ("type": "object").';
    } catch {
      rootNote = null;
    }
  }
  const rootKept = Object.keys(root.meta.extra);
  const ctx: RowContext = {
    base,
    idPrefix,
    disabled,
    patch: (key, patch) => commit(patchRow(rows, key, patch)),
    remove: (key) => commit(dropRow(rows, key)),
    addNested: (key) => commit(addChild(rows, key)),
  };

  return (
    <fieldset className="flex flex-col gap-2" data-testid={`${idPrefix}-editor`}>
      <legend className="field-label">{label}</legend>
      {hint && <div className="text-xs text-ink-soft">{hint}</div>}

      <div className="flex flex-wrap items-center gap-2">
        {jsonToggle && (
          <div role="group" aria-label={`${label} view`} className="flex gap-1">
            <Button size="sm" aria-pressed={!showJson} disabled={!formAvailable} onClick={() => setView('form')}>
              Form
            </Button>
            <Button size="sm" aria-pressed={showJson} onClick={() => setView('json')}>
              JSON
            </Button>
          </div>
        )}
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
          The field list cannot show this schema ({model.reason}), so it is edited as JSON. Nothing is lost.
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
        <SchemaJsonText
          label={label}
          value={value}
          disabled={disabled}
          onText={(text) => {
            lastEmitted.current = text;
            onChange(text);
            const next = schemaToRows(text);
            if (next.kind === 'rows') {
              setRows(next.rows);
              setRoot(next.root);
            }
          }}
        />
      ) : (
        <div className="flex flex-col gap-2">
          {rows.length === 0 && <p className="text-sm text-ink-soft">No fields. {disabled ? 'This version has no schema.' : 'Add a field to declare a schema, or leave empty for plain text.'}</p>}
          <ul className="flex flex-col gap-2">
            {rows.map((r) => (
              <FieldRowView key={r.key} row={r} ctx={ctx} nested={false} />
            ))}
          </ul>
          {!disabled && (
            <div>
              <Button size="sm" onClick={() => commit([...rows, newRow()])}>
                Add a field
              </Button>
            </div>
          )}
          {(rows.length > 0 || root.title !== '' || rootKept.length > 0) && (
            <details className="rounded-sm border border-line bg-bg" data-testid={`${idPrefix}-settings`}>
              <summary className="cursor-pointer select-none px-2 py-1 text-xs font-medium text-ink-soft">Schema settings</summary>
              <div className="flex flex-col gap-2 px-2 pb-2 pt-1">
                <div>
                  <label className="field-label" htmlFor={`${base}-title`}>
                    Title
                  </label>
                  <input id={`${base}-title`} className={CELL} value={root.title} disabled={disabled} onChange={(e) => commit(rows, { ...root, title: e.target.value })} />
                </div>
                <label className="flex items-center gap-1 text-sm text-ink">
                  <input type="checkbox" checked={root.closed} disabled={disabled} onChange={(e) => commit(rows, { ...root, closed: e.target.checked })} />
                  Refuse fields that are not listed
                </label>
                {rootKept.length > 0 && (
                  <p className="text-xs text-ink-soft" data-testid={`${idPrefix}-root-kept`}>
                    Also set, and kept as written: <span className="font-mono">{rootKept.join(', ')}</span>. Edit these under Advanced.
                  </p>
                )}
              </div>
            </details>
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

/**
 * The plain JSON text box of a schema.
 * @param props The label (for the accessible name), the text, whether read-only, and the change callback.
 * @returns A monospace textarea named "<label> as JSON".
 */
function SchemaJsonText({ label, value, disabled, onText }: { label: string; value: string; disabled: boolean; onText: (text: string) => void }) {
  return (
    <textarea
      aria-label={`${label} as JSON`}
      className="field-input font-mono"
      rows={12}
      spellCheck={false}
      value={value}
      disabled={disabled}
      placeholder="No schema: the agent works with plain text."
      onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onText(e.target.value)}
    />
  );
}

/**
 * The JSON text of a schema, for the Advanced section of an editor that shows the field list elsewhere.
 * @param props The label, the same text value the field list edits, the change callback, whether read-only, and an id prefix for test ids.
 * @returns The JSON textarea with a syntax message when the text is not JSON. It edits the same value as the field list, so switching between them loses nothing.
 */
export function SchemaJsonField({ label, value, onChange, disabled = false, idPrefix }: { label: string; value: string; onChange: (text: string) => void; disabled?: boolean; idPrefix: string }) {
  const model = schemaToRows(value);
  return (
    <div className="flex flex-col gap-1" data-testid={`${idPrefix}-json`}>
      <span className="field-label">{label}</span>
      {model.kind === 'invalid' && (
        <p className="text-xs rounded-sm bg-danger-tint px-2 py-1 text-danger" role="alert" data-testid={`${idPrefix}-json-syntax`}>
          {model.error}
        </p>
      )}
      <SchemaJsonText label={label} value={value} disabled={disabled} onText={onChange} />
    </div>
  );
}
