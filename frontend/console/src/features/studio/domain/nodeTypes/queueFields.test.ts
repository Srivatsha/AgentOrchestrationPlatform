/**
 * File: queueFields.test.ts
 * Added 2026-11-28 (build-queue-dispatch). Proves the pure list helpers of the work queue steps: the fields mapping round trip, the reporting fields round trip and its type rule,
 * the name rules, the 30-field limit and the "Add at least one field." rule.
 */
import { describe, expect, it } from 'vitest';
import { fieldNameProblems, fieldsMappingProblems, readFieldRows, readReportingFields, reportingFieldProblems, writeFieldRows, writeReportingFields, type ReportingFieldRow } from './queueFields';

describe('fields mapping rows', () => {
  it('round-trips rows through the JSON mapping, keeping order', () => {
    const rows = [{ name: 'invoice', value: '{{item.Invoice_Number}}' }, { name: 'amount', value: '{{item.Amount}}' }];
    const text = writeFieldRows(rows);
    expect(JSON.parse(text)).toEqual({ invoice: '{{item.Invoice_Number}}', amount: '{{item.Amount}}' });
    expect(readFieldRows(text)).toEqual({ ok: true, rows });
  });

  it('leaves blank-name rows out and writes nothing for no rows', () => {
    expect(writeFieldRows([{ name: '', value: 'x' }])).toBe('');
    expect(readFieldRows('')).toEqual({ ok: true, rows: [] });
  });

  it('cannot show non-text values, lists or bad JSON as rows', () => {
    expect(readFieldRows('{"a":1}').ok).toBe(false);
    expect(readFieldRows('[1]').ok).toBe(false);
    expect(readFieldRows('{').ok).toBe(false);
  });

  it('requires one field only when asked, and checks names', () => {
    expect(fieldsMappingProblems('', true)).toEqual(['Add at least one field.']);
    expect(fieldsMappingProblems('', false)).toEqual([]);
    expect(fieldsMappingProblems('{"a b":"x"}', true)).toEqual(['Field names may contain letters, numbers and underscores.']);
    expect(fieldsMappingProblems('{"amount":12.5}', true)).toEqual([]);
    expect(fieldsMappingProblems('[1]', false)).toEqual(['The fields must be a set of named values.']);
  });
});

describe('reporting fields', () => {
  it('round-trips with the type, and a missing type is text', () => {
    const rows: ReportingFieldRow[] = [{ name: 'amount', value: '{{item.Amount}}', type: 'number' }, { name: 'ok', value: 'true', type: 'boolean' }];
    expect(readReportingFields(writeReportingFields(rows))).toEqual({ ok: true, rows });
    expect(readReportingFields('[{"name":"a","value":"x"}]')).toEqual({ ok: true, rows: [{ name: 'a', value: 'x', type: 'text' }] });
  });

  it('refuses an unknown type and a non-list', () => {
    expect(readReportingFields('[{"name":"a","value":"x","type":"money"}]').ok).toBe(false);
    expect(readReportingFields('{}').ok).toBe(false);
  });

  it('flags more than 30 fields, bad and repeated names and a missing value', () => {
    const many = Array.from({ length: 31 }, (_, i) => ({ name: `f${i}`, value: 'x', type: 'text' as const }));
    expect(reportingFieldProblems(many)).toContain('Add at most 30 reporting fields.');
    expect(reportingFieldProblems(many.slice(0, 30))).toEqual([]);
    expect(reportingFieldProblems([{ name: 'a-b', value: 'x', type: 'text' }])).toContain('Field names may contain letters, numbers and underscores.');
    expect(fieldNameProblems(['A', 'a'])).toEqual(['Each field name can be used only once.']);
    expect(reportingFieldProblems([{ name: 'a', value: ' ', type: 'text' }])).toEqual(['Give every reporting field a value.']);
  });
});
