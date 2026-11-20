/**
 * File: SchemaEditor.test.tsx
 * Tests for the schema editor and its form model (build-agent-contracts): the form round-trips to JSON Schema and back
 * (nested objects and lists of objects, required, description), anything the form cannot show is sent to the JSON view
 * without loss, syntax and root problems are shown, templates load, server problems are listed with their paths, and a
 * read-only editor has no controls that change anything.
 * Updated 2026-11-20 (build-console-polish): the list now keeps every other keyword as written and nests to any depth, so enum,
 * $ref, additionalProperties and deeper nesting open in the list; only a schema that is not made of object schemas is sent to
 * JSON. Starter-template coverage lives in schemaTemplates.test.ts.
 */
import { fireEvent, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { SchemaEditor, type SchemaProblem, type SchemaTemplate } from './SchemaEditor';
import { newRow, rowProblems, rowsToSchemaText, schemaTextProblem, schemaToRows } from './schemaForm';

describe('schemaForm round trip', () => {
  it('turns rows into a JSON Schema object and back to the same rows', () => {
    const rows = [
      newRow({ name: 'vendor', type: 'string', required: true, description: 'Vendor name' }),
      newRow({ name: 'total', type: 'number' }),
      newRow({ name: 'address', type: 'object', required: true, children: [newRow({ name: 'city', type: 'string', required: true }), newRow({ name: 'tags', type: 'array', itemType: 'string' })] }),
      newRow({ name: 'lines', type: 'array', itemType: 'object', children: [newRow({ name: 'amount', type: 'number', required: true })] }),
    ];
    const text = rowsToSchemaText(rows);
    expect(JSON.parse(text)).toEqual({
      type: 'object',
      properties: {
        vendor: { type: 'string', description: 'Vendor name' },
        total: { type: 'number' },
        address: { type: 'object', properties: { city: { type: 'string' }, tags: { type: 'array', items: { type: 'string' } } }, required: ['city'] },
        lines: { type: 'array', items: { type: 'object', properties: { amount: { type: 'number' } }, required: ['amount'] } },
      },
      required: ['vendor', 'address'],
    });
    const back = schemaToRows(text);
    expect(back.kind).toBe('rows');
    expect(rowsToSchemaText(back.kind === 'rows' ? back.rows : [])).toBe(text);
  });

  it('writes no schema for rows without names, and skips unnamed rows', () => {
    expect(rowsToSchemaText([])).toBe('');
    expect(rowsToSchemaText([newRow()])).toBe('');
    expect(JSON.parse(rowsToSchemaText([newRow(), newRow({ name: 'a' })]))).toEqual({ type: 'object', properties: { a: { type: 'string' } } });
  });

  it.each(['{"type":"object"}', '{"type":"object","properties":{}}', '{"type":"object","properties":{},"required":[]}'])(
    'keeps a bare object schema %s as it was, also after a field is added and removed',
    (source) => {
      const model = schemaToRows(source);
      if (model.kind !== 'rows') throw new Error('expected rows');
      const same = rowsToSchemaText(model.rows, model.root);
      expect(same).not.toBe('');
      expect(JSON.parse(same)).toEqual(JSON.parse(source));
      expect(Object.keys(JSON.parse(same) as object)).toEqual(Object.keys(JSON.parse(source) as object));
      const added = rowsToSchemaText([...model.rows, newRow({ name: 'a' })], model.root);
      expect(JSON.parse(added)).toMatchObject({ type: 'object', properties: { a: { type: 'string' } } });
      const again = schemaToRows(added);
      if (again.kind !== 'rows') throw new Error('expected rows');
      const removed = rowsToSchemaText(again.rows.filter((r) => r.name !== 'a'), again.root);
      expect(removed).not.toBe('');
      expect(JSON.parse(removed)).toMatchObject({ type: 'object' });
    },
  );

  it('reads blank text as no rows and reports text that is not JSON as invalid', () => {
    expect(schemaToRows('')).toMatchObject({ kind: 'rows', rows: [] });
    expect(schemaToRows('{bad').kind).toBe('invalid');
    expect(schemaToRows('[1]').kind).toBe('invalid');
  });

  it('shows allowed values, $ref, additionalProperties and deeper nesting in the list, and calls only non-object schemas unsupported', () => {
    const rowsOf = (schema: unknown) => {
      const model = schemaToRows(JSON.stringify(schema));
      return model.kind === 'rows' ? model.rows : model.kind;
    };
    expect(rowsOf({ type: 'object', properties: { a: { type: 'string', enum: ['x'] } } })).toHaveLength(1);
    expect(rowsOf({ type: 'object', properties: { a: { $ref: '#/$defs/x' } }, $defs: { x: { type: 'string' } } })).toHaveLength(1);
    expect(rowsOf({ type: 'object', properties: { a: { type: 'object', properties: { b: { type: 'object', properties: {} } } } } })).toHaveLength(1);
    expect(rowsOf({ type: 'object', additionalProperties: false, properties: {} })).toEqual([]);
    expect(rowsOf({ type: 'object', properties: { a: { type: 'array', items: { type: 'array', items: { type: 'string' } } } } })).toHaveLength(1);
    const reason = (schema: unknown) => {
      const model = schemaToRows(JSON.stringify(schema));
      return model.kind === 'unsupported' ? model.reason : model.kind;
    };
    expect(reason({ type: 'array', items: { type: 'string' } })).toContain('not an object schema');
    expect(reason({ type: 'object', properties: { a: true } })).toContain('not a schema object');
    expect(reason({ type: 'object', properties: [] })).toContain('not an object');
    expect(reason({ type: 'object', properties: { a: { type: 'array', items: [{ type: 'string' }] } } })).toContain('not a schema object');
  });

  it('keeps unedited keywords as written and in their original order when a row is edited', () => {
    const original = { $schema: 'https://json-schema.org/draft/2020-12/schema', title: 'T', type: 'object', properties: { id: { type: 'string', pattern: '^[a-z]+$', format: 'x', description: 'd' } }, required: ['id', 'ghost'], anyOf: [{ required: ['id'] }], additionalProperties: false };
    const model = schemaToRows(JSON.stringify(original));
    if (model.kind !== 'rows') throw new Error('expected rows');
    const edited = [{ ...model.rows[0], description: 'changed' }];
    const out = JSON.parse(rowsToSchemaText(edited, model.root)) as Record<string, unknown>;
    expect(Object.keys(out)).toEqual(Object.keys(original));
    expect(out['required']).toEqual(['id', 'ghost']);
    expect(out['anyOf']).toEqual(original.anyOf);
    expect(out['properties']).toEqual({ id: { type: 'string', pattern: '^[a-z]+$', format: 'x', description: 'changed' } });
  });

  it('finds repeated names and settings without a name', () => {
    expect(rowProblems([newRow({ name: 'a' }), newRow({ name: 'a' })])).toEqual(['the name "a" is used twice.']);
    expect(rowProblems([newRow({ description: 'orphan' })])).toEqual(['a row has settings but no name.']);
    expect(rowProblems([newRow({ name: 'ok' })])).toEqual([]);
  });
});

describe('schemaTextProblem', () => {
  it('accepts blank and object schemas, and reports bad JSON, a non-object and (for input) a non-object root', () => {
    expect(schemaTextProblem('', true)).toBeNull();
    expect(schemaTextProblem('{"type":"object"}', true)).toBeNull();
    expect(schemaTextProblem('{"type":"string"}', false)).toBeNull();
    expect(schemaTextProblem('{bad', false)).toMatch(/Not valid JSON/);
    expect(schemaTextProblem('[1]', false)).toMatch(/must be a JSON object/);
    expect(schemaTextProblem('{"type":"string"}', true)).toMatch(/object schema/);
  });
});

/** Renders the editor with real state so edits flow back into `value`. */
function Harness({ initial = '', disabled = false, serverErrors, templates, requireObjectRoot, onText }: { initial?: string; disabled?: boolean; serverErrors?: SchemaProblem[]; templates?: SchemaTemplate[]; requireObjectRoot?: boolean; onText?: (t: string) => void }) {
  const [value, setValue] = useState(initial);
  return (
    <SchemaEditor
      idPrefix="s"
      label="Test schema"
      value={value}
      disabled={disabled}
      serverErrors={serverErrors}
      templates={templates}
      requireObjectRoot={requireObjectRoot}
      hint="A hint."
      onChange={(t) => {
        setValue(t);
        onText?.(t);
      }}
    />
  );
}

describe('SchemaEditor', () => {
  it('builds a schema from the form and shows it in the JSON view', () => {
    const onText = vi.fn();
    render(<Harness onText={onText} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'total' } });
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'number' } });
    fireEvent.click(screen.getByLabelText('Required'));
    fireEvent.change(screen.getByLabelText(/^Description/), { target: { value: 'The total' } });
    const last = onText.mock.calls[onText.mock.calls.length - 1][0] as string;
    expect(JSON.parse(last)).toEqual({ type: 'object', properties: { total: { type: 'number', description: 'The total' } }, required: ['total'] });
    fireEvent.click(screen.getByRole('button', { name: 'JSON' }));
    expect(JSON.parse((screen.getByLabelText('Test schema as JSON') as HTMLTextAreaElement).value)).toEqual(JSON.parse(last));
  });

  it('keeps a row that has no name yet instead of losing it while you type', () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    fireEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    expect(screen.getAllByTestId('s-row')).toHaveLength(2);
  });

  it('adds nested fields to an object and to a list of objects, to any depth', () => {
    const onText = vi.fn();
    render(<Harness onText={onText} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'lines' } });
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'array' } });
    fireEvent.change(screen.getByLabelText('Items'), { target: { value: 'object' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add a nested field' }));
    const names = screen.getAllByLabelText('Name');
    fireEvent.change(names[1], { target: { value: 'amount' } });
    const last = onText.mock.calls[onText.mock.calls.length - 1][0] as string;
    expect(JSON.parse(last).properties.lines).toEqual({ type: 'array', items: { type: 'object', properties: { amount: { type: 'string' } } } });
    // A nested row may itself be an object: there is no depth limit.
    const nestedType = screen.getAllByLabelText('Type')[1] as HTMLSelectElement;
    expect(within(nestedType).getAllByRole('option').map((o) => o.textContent)).toContain('object');
    fireEvent.change(nestedType, { target: { value: 'object' } });
    const addButtons = screen.getAllByRole('button', { name: 'Add a nested field' });
    fireEvent.click(addButtons[0]);
    fireEvent.change(screen.getAllByLabelText('Name')[2], { target: { value: 'deep' } });
    const text = onText.mock.calls[onText.mock.calls.length - 1][0] as string;
    expect(JSON.parse(text).properties.lines.items.properties.amount.properties.deep).toEqual({ type: 'string' });
  });

  it('removes a field', () => {
    const onText = vi.fn();
    render(<Harness initial='{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"string"}}}' onText={onText} />);
    fireEvent.click(screen.getByRole('button', { name: 'Remove a' }));
    expect(JSON.parse(onText.mock.calls[0][0] as string).properties).toEqual({ b: { type: 'string' } });
  });

  it('opens on the JSON view with an explanation when the schema is not an object schema, and loses nothing', () => {
    const schema = '{"type":"array","items":{"type":"string"}}';
    render(<Harness initial={schema} />);
    expect(screen.getByTestId('s-unsupported')).toHaveTextContent('not an object schema');
    expect(screen.getByRole('button', { name: 'Form' })).toBeDisabled();
    expect((screen.getByLabelText('Test schema as JSON') as HTMLTextAreaElement).value).toBe(schema);
  });

  it('edits allowed values, pattern, length and range under More options', () => {
    const onText = vi.fn();
    render(<Harness initial='{"type":"object","properties":{"code":{"type":"string"},"qty":{"type":"integer"}}}' onText={onText} />);
    const last = () => JSON.parse(onText.mock.calls[onText.mock.calls.length - 1][0] as string) as { properties: Record<string, unknown> };
    fireEvent.click(screen.getAllByRole('button', { name: 'Add an allowed value' })[0]);
    fireEvent.change(screen.getByLabelText('Allowed value 1'), { target: { value: 'A' } });
    fireEvent.change(screen.getByLabelText('Pattern'), { target: { value: '^[A-Z]$' } });
    fireEvent.change(screen.getByLabelText('Shortest length'), { target: { value: '1' } });
    fireEvent.change(screen.getByLabelText('Longest length'), { target: { value: '3' } });
    fireEvent.change(screen.getByLabelText('Smallest value'), { target: { value: '0' } });
    fireEvent.change(screen.getByLabelText('Largest value'), { target: { value: '9' } });
    expect(last().properties).toEqual({ code: { type: 'string', enum: ['A'], pattern: '^[A-Z]$', minLength: 1, maxLength: 3 }, qty: { type: 'integer', minimum: 0, maximum: 9 } });
    fireEvent.click(screen.getByRole('button', { name: 'Remove allowed value 1' }));
    expect(last().properties).toMatchObject({ code: { type: 'string', pattern: '^[A-Z]$' } });
    expect(JSON.stringify(last().properties)).not.toContain('enum');
  });

  it('warns about a limit that is not a number and says which keywords are kept as written', () => {
    render(<Harness initial='{"type":"object","properties":{"s":{"type":"string","minLength":"x","format":"date"}},"anyOf":[{"required":["s"]}]}' />);
    expect(screen.getByTestId('s-kept')).toHaveTextContent('minLength, format');
    expect(screen.getByTestId('s-root-kept')).toHaveTextContent('anyOf');
    fireEvent.change(screen.getByLabelText('Shortest length'), { target: { value: 'abc' } });
    expect(screen.getByTestId('s-form-problems')).toHaveTextContent('shortest length must be a number');
  });

  it('shows a syntax message for text that is not JSON, and re-enables the form once the text is a simple schema again', () => {
    render(<Harness initial="{bad" />);
    expect(screen.getByTestId('s-syntax')).toHaveTextContent(/Not valid JSON/);
    fireEvent.change(screen.getByLabelText('Test schema as JSON'), { target: { value: '{"type":"object","properties":{"a":{"type":"string"}}}' } });
    expect(screen.queryByTestId('s-syntax')).toBeNull();
    expect(screen.getByRole('button', { name: 'Form' })).toBeEnabled();
    fireEvent.click(screen.getByRole('button', { name: 'Form' }));
    expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe('a');
  });

  it('warns when an input schema is not an object schema', () => {
    render(<Harness initial='{"type":"string"}' requireObjectRoot />);
    expect(screen.getByTestId('s-root')).toHaveTextContent(/object schema/);
  });

  it('loads an example template and clears the schema', () => {
    const onText = vi.fn();
    render(<Harness templates={[{ label: 'Extractor', schema: { type: 'object', properties: { vendor: { type: 'string' } } } }]} onText={onText} />);
    fireEvent.click(screen.getByRole('button', { name: 'Load example: Extractor' }));
    expect(JSON.parse(onText.mock.calls[0][0] as string)).toEqual({ type: 'object', properties: { vendor: { type: 'string' } } });
    expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe('vendor');
    fireEvent.click(screen.getByRole('button', { name: 'Clear schema' }));
    expect(onText).toHaveBeenLastCalledWith('');
    expect(screen.queryByLabelText('Name')).toBeNull();
  });

  it('lists server problems with their paths', () => {
    render(<Harness initial='{"type":"object","properties":{"a":{"type":"string"}}}' serverErrors={[{ code: 'SCHEMA_INVALID', path: '$.properties.a.type', message: 'Unknown type.' }]} />);
    const list = screen.getByTestId('s-server-errors');
    expect(list).toHaveTextContent('$.properties.a.type');
    expect(list).toHaveTextContent('Unknown type.');
    expect(list).toHaveTextContent('SCHEMA_INVALID');
  });

  it('is read-only when disabled: no add, remove, clear or template buttons, and every control is disabled', () => {
    render(<Harness initial='{"type":"object","properties":{"a":{"type":"string"}}}' disabled templates={[{ label: 'X', schema: {} }]} />);
    expect(screen.queryByRole('button', { name: 'Add a field' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Remove a' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Clear schema' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Load example/ })).toBeNull();
    expect(screen.getByLabelText('Name')).toBeDisabled();
    expect(screen.getByLabelText('Type')).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'JSON' }));
    expect(screen.getByLabelText('Test schema as JSON')).toBeDisabled();
  });
});
