/**
 * File: schemaTemplates.test.tsx
 * Added 2026-11-20 (build-console-polish). The owner's rule: no starter template's schema may fall back to raw JSON. This reads
 * every agent template the platform ships (the JSON definitions under src/AgentCatalog), and for each input and output schema
 * proves that (1) the field list model reads it (kind `rows`, never `unsupported`), (2) writing the rows back gives identical
 * JSON, byte for byte once pretty-printed (so keywords the list does not edit are kept, in order), (3) the editor opens it in the
 * list with a row for every top-level property and no "cannot show" message, (4) an edit changes only what was edited, and
 * (5) switching between the list and the JSON text under Advanced loses nothing.
 */
import { fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import { SchemaEditor, SchemaJsonField } from './SchemaEditor';
import { rowsToSchemaText, schemaToRows } from './schemaForm';

/** The shipped template definitions, read at build time from the backend folder (so the test follows the templates, not a copy). */
const FILES = import.meta.glob<Record<string, unknown>>('../../../../../src/AgentCatalog/AgentPlatform.AgentCatalog.Application/Templates/Definitions/*.template.json', { eager: true, import: 'default' });

interface Case {
  readonly template: string;
  readonly which: 'inputSchema' | 'outputSchema';
  readonly schema: Record<string, unknown>;
}

/** Every schema of every shipped template (a template with no schema has none to test). */
function loadCases(): Case[] {
  const out: Case[] = [];
  for (const t of Object.values(FILES)) {
    for (const which of ['inputSchema', 'outputSchema'] as const) {
      const schema = t[which];
      if (schema && typeof schema === 'object') out.push({ template: String(t['templateId']), which, schema: schema as Record<string, unknown> });
    }
  }
  return out;
}

const CASES = loadCases();

describe('starter template schemas open in the field list', () => {
  it('finds the shipped templates', () => {
    expect(CASES.length).toBeGreaterThanOrEqual(8);
    expect(new Set(CASES.map((c) => c.template)).size).toBeGreaterThanOrEqual(4);
  });

  for (const c of CASES) {
    const name = `${c.template} ${c.which}`;
    const text = JSON.stringify(c.schema, null, 2);

    it(`${name}: the model reads it (not unsupported) and writes identical JSON back`, () => {
      const model = schemaToRows(text);
      expect(model.kind).toBe('rows');
      if (model.kind !== 'rows') return;
      expect(rowsToSchemaText(model.rows, model.root)).toBe(text);
      expect(JSON.parse(rowsToSchemaText(model.rows, model.root))).toEqual(c.schema);
    });

    it(`${name}: the editor shows a row per top-level property and never the JSON fallback`, () => {
      render(<SchemaEditor idPrefix="t" label="Schema" value={text} onChange={() => undefined} jsonToggle={false} />);
      expect(screen.queryByTestId('t-unsupported')).toBeNull();
      expect(screen.queryByLabelText('Schema as JSON')).toBeNull();
      const top = Object.keys((c.schema['properties'] ?? {}) as object).length;
      const rows = screen.getAllByTestId('t-row');
      expect(rows.length).toBeGreaterThanOrEqual(top);
    });

    it(`${name}: an edit changes only the edited field and keeps everything else`, () => {
      const model = schemaToRows(text);
      if (model.kind !== 'rows' || model.rows.length === 0) return;
      const newDescription = `${model.rows[0].description}(edited)`;
      const edited = model.rows.map((r, i) => (i === 0 ? { ...r, description: newDescription } : r));
      const out = JSON.parse(rowsToSchemaText(edited, model.root)) as Record<string, unknown>;
      const expected = JSON.parse(text) as Record<string, unknown>;
      const firstName = model.rows[0].name;
      const props = expected['properties'] as Record<string, Record<string, unknown>>;
      props[firstName] = { ...props[firstName], description: newDescription };
      expect(Object.keys(out)).toEqual(Object.keys(expected));
      expect({ ...out, properties: undefined }).toEqual({ ...expected, properties: undefined });
      const outProps = out['properties'] as Record<string, Record<string, unknown>>;
      for (const key of Object.keys(props)) if (key !== firstName) expect(outProps[key]).toEqual(props[key]);
      expect(outProps[firstName]['description']).toBe(newDescription);
    });
  }
});

/** The field list and the Advanced JSON text on one shared value, as the agent editor wires them. */
function Both({ initial, onValue }: { initial: string; onValue: (t: string) => void }) {
  const [value, setValue] = useState(initial);
  const change = (t: string) => {
    setValue(t);
    onValue(t);
  };
  return (
    <>
      <SchemaEditor idPrefix="a" label="Output schema" value={value} onChange={change} jsonToggle={false} />
      <SchemaJsonField idPrefix="a" label="Output schema" value={value} onChange={change} />
    </>
  );
}

describe('field list and JSON text are one value', () => {
  const doc = CASES.find((c) => c.template === 'document-extractor' && c.which === 'outputSchema');

  it('a field edit shows in the JSON text, and a JSON edit shows in the field list, losing nothing', () => {
    if (!doc) throw new Error('document-extractor output schema not found');
    const text = JSON.stringify(doc.schema, null, 2);
    let latest = text;
    render(<Both initial={text} onValue={(t) => (latest = t)} />);
    const json = () => screen.getByLabelText('Output schema as JSON') as HTMLTextAreaElement;
    expect(json().value).toBe(text);

    // List to JSON: add a field; every original keyword is still in the text.
    fireEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    const names = screen.getAllByLabelText('Name');
    fireEvent.change(names[names.length - 1], { target: { value: 'extra' } });
    const afterList = JSON.parse(json().value) as Record<string, unknown>;
    expect(Object.keys(afterList)).toEqual(Object.keys(doc.schema));
    expect((afterList['properties'] as Record<string, unknown>)['extra']).toEqual({ type: 'string' });
    expect(afterList['anyOf']).toEqual(doc.schema['anyOf']);
    expect(afterList['$defs']).toEqual(doc.schema['$defs']);
    expect(afterList['$schema']).toEqual(doc.schema['$schema']);

    // JSON to list: rename a property in the text; the list follows.
    const edited = json().value.replace('"extra"', '"renamed"');
    fireEvent.change(json(), { target: { value: edited } });
    expect(screen.getAllByLabelText('Name').some((n) => (n as HTMLInputElement).value === 'renamed')).toBe(true);
    expect(JSON.parse(latest)).toEqual(JSON.parse(edited));
  });
});

describe('field list accessibility', () => {
  it('every input, select and button has an accessible name, and the sections are labelled', () => {
    const rich = CASES.find((c) => c.template === 'validator' && c.which === 'outputSchema');
    if (!rich) throw new Error('validator output schema not found');
    const { container } = render(<SchemaEditor idPrefix="x" label="Output schema" value={JSON.stringify(rich.schema, null, 2)} onChange={() => undefined} jsonToggle={false} />);
    // Open every "More options" so its controls are in the page, then check each control.
    container.querySelectorAll('details').forEach((d) => d.setAttribute('open', ''));
    const controls = Array.from(container.querySelectorAll('input, select, textarea, button'));
    expect(controls.length).toBeGreaterThan(10);
    for (const el of controls) expect(el, el.outerHTML.slice(0, 120)).toHaveAccessibleName();
    expect(screen.getByRole('group', { name: 'Output schema' })).toBeInTheDocument();
  });
});
