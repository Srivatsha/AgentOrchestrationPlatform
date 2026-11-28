// File: readTableNodeType.test.ts
// Proves the "file.read_table" node type definition (build-tabular-file-reading, T4): its place in the registry and palette group, its
// schema defaults (the descriptor's), that ArtifactId is the one bindable property and required (the server's promotion rule),
// the validation codes for bad option values, and the canvas sub-label. The parity test (nodeTypeParity.test.ts) separately
// proves the whole schema equals the server descriptor.

import { describe, expect, it } from 'vitest';
import type { GraphNode, WorkflowGraph } from '../types';
import { readTableNodeType, readTableSubLabel, READ_TABLE_TYPE_ID } from './readTableNodeType';
import { buildNodeTypeRegistry } from './registry';

const GRAPH: WorkflowGraph = { startNodeId: 'n1', nodes: [], edges: [] };

/** A file.read_table node with the given properties over a bound file. */
function node(properties: Record<string, string> = {}): GraphNode {
  return { nodeId: 'n1', nodeType: READ_TABLE_TYPE_ID, properties: { ArtifactId: '{{input.attachments[0].artifactId}}', ...properties } };
}

/** The codes validate() reports for a node. */
function codes(n: GraphNode): string[] {
  return readTableNodeType.validate(n, GRAPH).map((i) => i.code);
}

describe('file.read_table node type', () => {
  it('is an action in the Actions palette group named Read table, registered after tool.run', () => {
    const keys = [...buildNodeTypeRegistry(['HttpApi']).keys()];
    expect(keys.indexOf('file.read_table')).toBe(keys.indexOf('tool.run') + 1);
    expect(readTableNodeType.category).toBe('action');
    expect(readTableNodeType.paletteGroup).toBe('Actions');
    expect(readTableNodeType.displayName).toBe('Read table');
  });

  it('binds only the file, offers no retry keys, and defaults the options as the descriptor does', () => {
    const s = readTableNodeType.getPropertySchema();
    expect(Object.entries(s).filter(([, f]) => f.bindable).map(([k]) => k)).toEqual(['ArtifactId']);
    expect(s.ArtifactId).toMatchObject({ required: true, role: 'input' });
    expect(s.MaxAttempts).toBeUndefined();
    expect(s.Format.default).toBe('auto');
    expect(s.HeaderRow.default).toBe('1');
    expect(s.MaxRows.default).toBe('500');
    expect(s.IfMoreRows.default).toBe('fail');
    expect(s.OnBadRow.default).toBe('fail');
    expect(s.SkipEmptyRows).toMatchObject({ type: 'enum', default: 'true', enumValues: ['true', 'false'] });
  });

  it('documents the rows result as its output', () => {
    expect(Object.keys(readTableNodeType.getOutputSchema!())).toEqual(['rows', 'rowCount', 'columns', 'truncated', 'skipped', 'skippedCount', 'file', 'untrusted']);
  });

  it('requires the file, like the server promotion rule', () => {
    expect(codes({ nodeId: 'n1', nodeType: READ_TABLE_TYPE_ID, properties: {} })).toEqual(['MISSING_REQUIRED_PROPERTY']);
    expect(codes(node({ ArtifactId: '   ' }))).toEqual(['MISSING_REQUIRED_PROPERTY']);
  });

  it('accepts a bound file with valid options', () => {
    expect(codes(node({ Format: 'xlsx', Sheet: 'Invoices', HeaderRow: '0', MaxRows: '500', DateFormat: 'dd/MM/yyyy', ColumnTypes: 'Amount = number\nInvoiceDate = date', Columns: 'Amount\nInvoiceDate', SkipEmptyRows: 'false' }))).toEqual([]);
  });

  it('rejects values the server would refuse', () => {
    expect(codes(node({ HeaderRow: '101' }))).toEqual(['TABLE_HEADER_ROW_INVALID']);
    expect(codes(node({ HeaderRow: '-1' }))).toEqual(['TABLE_HEADER_ROW_INVALID']);
    expect(codes(node({ MaxRows: '0' }))).toEqual(['TABLE_MAX_ROWS_INVALID']);
    expect(codes(node({ MaxRows: '501' }))).toEqual(['TABLE_MAX_ROWS_INVALID']);
    expect(codes(node({ DateFormat: 'yyyy*MM' }))).toEqual(['TABLE_DATE_FORMAT_INVALID']);
    expect(codes(node({ ColumnTypes: 'Amount = money' }))).toEqual(['TABLE_COLUMN_TYPES_INVALID']);
    expect(codes(node({ ColumnTypes: 'Amount' }))).toEqual(['TABLE_COLUMN_TYPES_INVALID']);
    expect(codes(node({ Format: 'pdf' }))).toEqual(['INVALID_ENUM_VALUE']);
    expect(codes(node({ SkipEmptyRows: 'yes' }))).toEqual(['INVALID_ENUM_VALUE']);
  });

  it('words the canvas sub-label from the format, sheet and header row', () => {
    expect(readTableSubLabel(node())).toBe('CSV or Excel to rows');
    expect(readTableSubLabel(node({ Sheet: 'Invoices', HeaderRow: '1' }))).toBe('Sheet Invoices, header row 1');
    expect(readTableSubLabel(node({ Format: 'csv', HeaderRow: '1' }))).toBe('CSV, header row 1');
    expect(readTableSubLabel(node({ Format: 'csv', HeaderRow: '0' }))).toBe('CSV, no header row');
    expect(readTableSubLabel(node({ Format: 'xlsx' }))).toBe('Excel, header row 1');
  });
});
