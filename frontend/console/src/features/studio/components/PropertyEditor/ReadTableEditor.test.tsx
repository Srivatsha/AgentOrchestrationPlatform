/**
 * File: ReadTableEditor.test.tsx
 * Added 2026-11-27 (build-tabular-file-reading, T4). Tests the Read table step editor with the real node type: the option groups shown per
 * format, the header-row checkbox, the column types table round-tripping to the `name = type` text, Columns to keep, the Skip empty
 * rows checkbox storing the words "true"/"false", the File field's placeholder, empty-file message and quick picks, and that the preview
 * panel shows only for a user who can author in a known project. A stateful wrapper keeps the node's properties like the real editor.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import type { ITablePreviewClient } from '@/shared/api/ITablePreviewClient';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { readTableNodeType } from '../../domain/nodeTypes/readTableNodeType';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { NodePropertyEditor } from './NodePropertyEditor';

const registry = buildNodeTypeRegistry(['HttpApi']);
const previewClient: ITablePreviewClient = { preview: vi.fn() };

/** Renders the full property editor for a Read table node and exposes the stored properties. */
function Harness({ initial = {}, graph, canPreviewTable = false, projectId = 'p-1', onChange }: { initial?: Record<string, string>; graph?: WorkflowGraph; canPreviewTable?: boolean; projectId?: string | null; onChange?: (p: Record<string, string>) => void }) {
  const [properties, setProperties] = useState<Record<string, string>>(initial);
  const node: GraphNode = { nodeId: 'read', nodeType: 'file.read_table', properties };
  return (
    <NodePropertyEditor
      node={node}
      definition={readTableNodeType}
      isStart={false}
      onPropertyChange={(k, v) => {
        const next = { ...properties, [k]: v };
        setProperties(next);
        onChange?.(next);
      }}
      onDisplayNameChange={() => {}}
      onSetAsStart={() => {}}
      onDelete={() => {}}
      graph={graph ?? { startNodeId: 'read', nodes: [node], edges: [] }}
      registry={registry}
      tablePreviewClient={previewClient}
      canPreviewTable={canPreviewTable}
      projectId={projectId}
    />
  );
}

describe('Read table step editor', () => {
  it('shows the File field with its placeholder, and the required message while it is empty', () => {
    render(<Harness />);
    expect(screen.getByLabelText(/^File/)).toHaveAttribute('placeholder', 'Pick the file, for example the first email attachment');
    expect(screen.getByTestId('prop-read-ArtifactId-required')).toHaveTextContent('Choose the file to read.');
  });

  it('hides the required message once a file is bound', () => {
    render(<Harness initial={{ ArtifactId: '{{input.attachments[0].artifactId}}' }} />);
    expect(screen.queryByTestId('prop-read-ArtifactId-required')).toBeNull();
  });

  it('shows Excel and CSV options for Auto, only Excel for Excel, only CSV for CSV', () => {
    render(<Harness />);
    expect(screen.getByTestId('read-table-excel-options')).toBeInTheDocument();
    expect(screen.getByTestId('read-table-csv-options')).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Excel'));
    expect(screen.getByTestId('read-table-excel-options')).toBeInTheDocument();
    expect(screen.queryByTestId('read-table-csv-options')).toBeNull();
    fireEvent.click(screen.getByLabelText('CSV'));
    expect(screen.queryByTestId('read-table-excel-options')).toBeNull();
    expect(screen.getByTestId('read-table-csv-options')).toBeInTheDocument();
  });

  it('stores Format, Sheet, Delimiter and Encoding in the descriptor forms', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness onChange={(p) => seen.push(p)} />);
    fireEvent.change(screen.getByLabelText('Sheet'), { target: { value: 'Invoices' } });
    fireEvent.change(screen.getByLabelText('Delimiter'), { target: { value: 'semicolon' } });
    fireEvent.change(screen.getByLabelText('Encoding'), { target: { value: 'windows-1252' } });
    fireEvent.click(screen.getByLabelText('Excel'));
    expect(seen[seen.length - 1]).toMatchObject({ Sheet: 'Invoices', Delimiter: 'semicolon', Encoding: 'windows-1252', Format: 'xlsx' });
  });

  it('turns the header row into 0 with the checkbox, and back to 1', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness onChange={(p) => seen.push(p)} />);
    const box = screen.getByLabelText('The file has no header row');
    fireEvent.click(box);
    expect(seen[seen.length - 1].HeaderRow).toBe('0');
    expect(screen.getByLabelText('Header row')).toBeDisabled();
    fireEvent.click(box);
    expect(seen[seen.length - 1].HeaderRow).toBe('1');
  });

  it('says why a header row of 101 is wrong', () => {
    render(<Harness initial={{ HeaderRow: '101' }} />);
    expect(screen.getByText('Header row must be a whole number from 0 to 100.')).toBeInTheDocument();
  });

  it('round-trips column types to the name = type text', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness initial={{ ColumnTypes: 'Amount = number' }} onChange={(p) => seen.push(p)} />);
    expect(screen.getByLabelText('Column 1 name')).toHaveValue('Amount');
    expect(screen.getByLabelText('Column 1 type')).toHaveValue('number');
    fireEvent.click(screen.getByRole('button', { name: 'Add column type' }));
    fireEvent.change(screen.getByLabelText('Column 2 name'), { target: { value: 'Invoice Date' } });
    expect(screen.getByText("Column type: choose a type for 'Invoice Date'.")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Column 2 type'), { target: { value: 'date' } });
    expect(seen[seen.length - 1].ColumnTypes).toBe('Amount = number\nInvoice Date = date');
    expect(screen.queryByText(/choose a type for/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Remove column type 1' }));
    expect(seen[seen.length - 1].ColumnTypes).toBe('Invoice Date = date');
  });

  it('offers the type labels as words and stores the descriptor words', () => {
    render(<Harness initial={{ ColumnTypes: 'Qty = integer' }} />);
    const select = screen.getByLabelText('Column 1 type');
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose a type', 'Text', 'Number', 'Whole number', 'Yes/No', 'Date', 'Date and time']);
    expect(select).toHaveValue('integer');
  });

  it('checks the date format characters', () => {
    render(<Harness initial={{ DateFormat: 'yyyy*MM' }} />);
    expect(screen.getByText('Date format may use only d, M, y, H, h, m, s, f, T and / - . : and spaces.')).toBeInTheDocument();
  });

  it('stores Columns to keep one name per line', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness onChange={(p) => seen.push(p)} />);
    fireEvent.change(screen.getByLabelText('Column names, one per line'), { target: { value: 'Amount\nQty' } });
    expect(seen[seen.length - 1].Columns).toBe('Amount\nQty');
  });

  it('shows Skip empty rows as a checkbox, on by default, storing "true" or "false"', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness onChange={(p) => seen.push(p)} />);
    const box = screen.getByLabelText('Skip empty rows');
    expect(box).toBeChecked();
    fireEvent.click(box);
    expect(seen[seen.length - 1].SkipEmptyRows).toBe('false');
    expect(box).not.toBeChecked();
    fireEvent.click(box);
    expect(seen[seen.length - 1].SkipEmptyRows).toBe('true');
  });

  it('stores the radio choices and max rows, and checks the max rows range', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness onChange={(p) => seen.push(p)} />);
    fireEvent.click(screen.getByLabelText('Take the first rows and mark the result truncated'));
    fireEvent.click(screen.getByLabelText('Skip the row and list it in the result'));
    fireEvent.change(screen.getByLabelText('Max rows'), { target: { value: '501' } });
    expect(seen[seen.length - 1]).toMatchObject({ IfMoreRows: 'takeFirst', OnBadRow: 'skip', MaxRows: '501' });
    expect(screen.getByText('Max rows must be a whole number from 1 to 500.')).toBeInTheDocument();
  });

  it('explains where the rows are and how to use them in a For Each', () => {
    render(<Harness />);
    const box = screen.getByTestId('read-table-output-info');
    expect(box).toHaveTextContent('Rows are in rows.');
    expect(box).toHaveTextContent('{{item.<column>}}');
    expect(box).toHaveTextContent('{{item._row}}');
  });

  it('offers the first email attachment quick pick, and the loop item only inside a loop', () => {
    const picked: string[] = [];
    render(<Harness onChange={(p) => picked.push(p.ArtifactId)} />);
    fireEvent.click(screen.getByRole('button', { name: 'Insert binding' }));
    const picks = screen.getByTestId('binding-quick-picks');
    expect(within(picks).queryByText("Current item's file")).toBeNull();
    fireEvent.click(within(picks).getByText('First email attachment'));
    expect(picked[picked.length - 1]).toBe('{{input.attachments[0].artifactId}}');
  });

  it('offers the current item\'s file inside a For Each body', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'loop',
      nodes: [
        { nodeId: 'loop', nodeType: 'loop.foreach', properties: { Source: 'input', Path: 'attachments' } },
        { nodeId: 'read', nodeType: 'file.read_table', properties: {} },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'loop', toNodeId: 'read', conditionType: 'OnSuccess' },
        { edgeId: 'e2', fromNodeId: 'read', toNodeId: 'loop', conditionType: 'OnSuccess' },
      ],
    };
    const picked: string[] = [];
    render(<Harness graph={graph} onChange={(p) => picked.push(p.ArtifactId)} />);
    fireEvent.click(screen.getByRole('button', { name: 'Insert binding' }));
    fireEvent.click(within(screen.getByTestId('binding-quick-picks')).getByText("Current item's file"));
    expect(picked[picked.length - 1]).toBe('{{item.artifactId}}');
  });

  it('shows the sample-file preview only for a user who can author, in a known project', () => {
    const { unmount } = render(<Harness canPreviewTable />);
    expect(screen.getByTestId('table-preview-panel')).toBeInTheDocument();
    unmount();
    const second = render(<Harness canPreviewTable={false} />);
    expect(screen.queryByTestId('table-preview-panel')).toBeNull();
    second.unmount();
    render(<Harness canPreviewTable projectId={null} />);
    expect(screen.queryByTestId('table-preview-panel')).toBeNull();
  });
});
