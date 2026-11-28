// File: readTable.test.ts
// Tests the Read table text helpers (build-tabular-file-reading, T4): the column-types text form round-trips through the table
// rows, the columns list round-trips, the value rules match the server's, the preview options are built in the descriptor's names
// and forms (numbers, a boolean for Skip empty rows, empty values left out), and file problems have their action hints.

import { describe, expect, it } from 'vitest';
import { buildPreviewOptions, previewHintFor } from './previewOptions';
import { columnTypeProblems, dateFormatProblem, formatColumnList, formatColumnTypes, headerRowProblem, maxRowsProblem, parseColumnList, parseColumnTypes } from './tableOptions';

describe('column types text form', () => {
  it('round-trips name = type lines', () => {
    const text = 'Amount = number\nInvoice Date = date\nQty = integer';
    expect(parseColumnTypes(text)).toEqual([
      { name: 'Amount', type: 'number' },
      { name: 'Invoice Date', type: 'date' },
      { name: 'Qty', type: 'integer' },
    ]);
    expect(formatColumnTypes(parseColumnTypes(text))).toBe(text);
  });

  it('keeps a header that contains an equals sign, and a name with no type yet', () => {
    expect(parseColumnTypes('a=b = text')).toEqual([{ name: 'a=b', type: 'text' }]);
    expect(formatColumnTypes([{ name: 'Amount', type: '' }, { name: '', type: 'text' }])).toBe('Amount');
  });

  it('reports a line without a known type, and too many lines', () => {
    expect(columnTypeProblems('Amount = money')).toEqual(["Column type: choose a type for 'Amount'."]);
    expect(columnTypeProblems('Amount')).toEqual(["Column type: choose a type for 'Amount'."]);
    expect(columnTypeProblems('Amount = number')).toEqual([]);
    expect(columnTypeProblems(Array.from({ length: 201 }, (_, i) => `c${i} = text`).join('\n'))).toEqual(['Column types: at most 200 columns.']);
  });
});

describe('columns to keep text form', () => {
  it('round-trips one name per line and drops blanks', () => {
    expect(parseColumnList('Amount\n\n  Invoice_Number \r\nQty')).toEqual(['Amount', 'Invoice_Number', 'Qty']);
    expect(formatColumnList(['Amount', ' ', 'Qty'])).toBe('Amount\nQty');
  });
});

describe('value rules', () => {
  it('accepts only the date format characters the server allows', () => {
    expect(dateFormatProblem('dd/MM/yyyy HH:mm:ss')).toBeNull();
    expect(dateFormatProblem('yyyy-MM-ddTHH:mm')).toBeNull();
    expect(dateFormatProblem('yyyy*MM')).toBe('Date format may use only d, M, y, H, h, m, s, f, T and / - . : and spaces.');
    expect(dateFormatProblem('d'.repeat(41))).not.toBeNull();
  });

  it('checks the header row (0 to 100) and max rows (1 to 500)', () => {
    expect(headerRowProblem('')).toBeNull();
    expect(headerRowProblem('0')).toBeNull();
    expect(headerRowProblem('100')).toBeNull();
    expect(headerRowProblem('101')).toBe('Header row must be a whole number from 0 to 100.');
    expect(headerRowProblem('1.5')).not.toBeNull();
    expect(maxRowsProblem('500')).toBeNull();
    expect(maxRowsProblem('0')).not.toBeNull();
    expect(maxRowsProblem('501')).not.toBeNull();
  });
});

describe('preview options', () => {
  it('uses the step property names with numbers and a boolean, leaving empty values out and never the file binding', () => {
    const options = buildPreviewOptions({ ArtifactId: '{{input.attachments[0].artifactId}}', Format: 'xlsx', Sheet: 'Invoices', HeaderRow: '2', MaxRows: '', SkipEmptyRows: 'false', ColumnTypes: 'Amount = number', Delimiter: '' });
    expect(options).toEqual({ Format: 'xlsx', Sheet: 'Invoices', HeaderRow: 2, SkipEmptyRows: false, ColumnTypes: 'Amount = number' });
  });

  it('lets an override replace a stored value for one request', () => {
    expect(buildPreviewOptions({ Sheet: 'A' }, { Sheet: 'B' })).toEqual({ Sheet: 'B' });
  });

  it('leaves out a header row that is not a whole number', () => {
    expect(buildPreviewOptions({ HeaderRow: 'x' })).toEqual({});
  });

  it('has an action hint for the row problems and none for an unknown code', () => {
    expect(previewHintFor('ROW_COLUMN_COUNT')).toContain('Skip');
    expect(previewHintFor('NOPE')).toBeNull();
  });
});
