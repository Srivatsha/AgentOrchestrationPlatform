/**
 * File: ReadTableSummary.test.tsx
 * Added 2026-11-27 (build-tabular-file-reading, T4). Tests the run page's Read table step detail: the output is recognised by its shape (a
 * success, a failure with a step code, and nothing else), the header facts, the "Showing 50 of N" row cap, the skipped list, the
 * truncated badge, the failure's plain text and code, and above all that every value is shown as PLAIN TEXT: a value "=1+1" and a
 * value "<b>x</b>" appear literally, and no HTML element, link or image is created from file data. Also through the step details
 * sections, so the wiring is covered.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { makeStepDetails } from '@/shared/test/runFixtures';
import { parseReadTableOutput, ReadTableSummary } from './ReadTableSummary';
import { StepDetailsSections } from './StepDetailsSections';

/** A success output with the given rows. */
function successOutput(rows: Record<string, unknown>[], extra: Record<string, unknown> = {}): string {
  return JSON.stringify({
    rows,
    rowCount: rows.length,
    columns: [
      { field: 'Invoice_Number', header: 'Invoice Number', type: 'text', index: 1 },
      { field: 'Amount', header: 'Amount', type: 'number', index: 2 },
    ],
    truncated: false,
    skipped: [],
    skippedCount: 0,
    file: { format: 'xlsx', sizeBytes: 1234, sheet: 'Invoices', sheets: [{ name: 'Invoices', hidden: false }], delimiter: null, encoding: null, dateSystem: '1900' },
    untrusted: true,
    ...extra,
  });
}

describe('parseReadTableOutput', () => {
  it('reads a success and a failure, and nothing else', () => {
    expect(parseReadTableOutput(successOutput([{ _row: 2, Invoice_Number: 'A', Amount: 1 }]), false)?.kind).toBe('result');
    expect(parseReadTableOutput('{"errorCode":"ROW_COLUMN_COUNT","row":12}', false)).toEqual({ kind: 'failure', errorCode: 'ROW_COLUMN_COUNT', row: 12, column: null });
    expect(parseReadTableOutput('{"errorCode":"SOMETHING_ELSE"}', false)).toBeNull();
    expect(parseReadTableOutput('{"summary":{"rowCount":1},"artifactRef":null}', false)).toBeNull();
    expect(parseReadTableOutput('not json', false)).toBeNull();
    expect(parseReadTableOutput(successOutput([]), true)).toBeNull();
    expect(parseReadTableOutput(null, false)).toBeNull();
  });
});

describe('ReadTableSummary', () => {
  it('shows the facts: format, sheet, rows read and skipped count', () => {
    const result = parseReadTableOutput(successOutput([{ _row: 2, Invoice_Number: 'A', Amount: 1 }], { skippedCount: 2, skipped: [{ row: 12, code: 'ROW_COLUMN_COUNT', message: 'Row 12 has 9 columns; the header has 8.' }] }), false)!;
    render(<ReadTableSummary result={result} />);
    const box = screen.getByTestId('read-table-summary');
    expect(box).toHaveTextContent('FormatExcel');
    expect(box).toHaveTextContent('SheetInvoices');
    expect(screen.getByTestId('read-table-rows-read')).toHaveTextContent('1');
    expect(screen.getByTestId('read-table-skipped-count')).toHaveTextContent('2');
    expect(screen.getByTestId('read-table-skipped')).toHaveTextContent('Row 12 has 9 columns; the header has 8.');
    expect(screen.queryByTestId('read-table-truncated')).toBeNull();
  });

  it('shows the first 50 rows with "Showing 50 of 312"', () => {
    const rows = Array.from({ length: 312 }, (_, i) => ({ _row: i + 2, Invoice_Number: `INV-${i}`, Amount: i }));
    render(<ReadTableSummary result={parseReadTableOutput(successOutput(rows), false)!} />);
    expect(within(screen.getByTestId('read-table-rows')).getAllByRole('row')).toHaveLength(51);
    expect(screen.getByTestId('read-table-showing')).toHaveTextContent('Showing 50 of 312');
  });

  it('shows the truncated badge', () => {
    const rows = Array.from({ length: 3 }, (_, i) => ({ _row: i + 2, Invoice_Number: 'x', Amount: i }));
    render(<ReadTableSummary result={parseReadTableOutput(successOutput(rows, { truncated: true }), false)!} />);
    expect(screen.getByTestId('read-table-truncated')).toHaveTextContent('First 3 rows only');
  });

  it('renders values as plain text: =1+1 and <b>x</b> appear literally and no element is built from them', () => {
    const rows = [
      { _row: 2, Invoice_Number: '=1+1', Amount: 1 },
      { _row: 3, Invoice_Number: '<b>x</b>', Amount: 2 },
      { _row: 4, Invoice_Number: '<a href="https://evil.example">click</a><img src=x onerror=alert(1)>', Amount: 3 },
      { _row: 5, Invoice_Number: '@SUM(A1)', Amount: null },
    ];
    render(<ReadTableSummary result={parseReadTableOutput(successOutput(rows), false)!} />);
    const table = screen.getByTestId('read-table-rows');
    expect(within(table).getByText('=1+1')).toBeInTheDocument();
    expect(within(table).getByText('<b>x</b>')).toBeInTheDocument();
    expect(within(table).getByText('@SUM(A1)')).toBeInTheDocument();
    expect(within(table).getByText('=1+1')).toHaveClass('font-mono');
    expect(table.querySelector('b, a, img, script')).toBeNull();
  });

  it('shows the plain error text and the code of a failed step', () => {
    render(<ReadTableSummary result={parseReadTableOutput('{"errorCode":"ROW_COLUMN_COUNT","row":12}', false)!} errorMessages={['ROW_COLUMN_COUNT: Row 12 has 9 columns; the header has 8.']} />);
    expect(screen.getByTestId('read-table-error')).toHaveTextContent('Row 12 has 9 columns; the header has 8.');
    expect(screen.getByTestId('read-table-error-code')).toHaveTextContent('ROW_COLUMN_COUNT');
    expect(screen.getByTestId('read-table-error')).toHaveTextContent('row 12');
  });
});

describe('Read table in the step details', () => {
  /** Renders the details sections over one reply. */
  function show(details: ReturnType<typeof makeStepDetails>) {
    return render(
      <ClientProvider clients={{ runStepDetailsClient: { getStepDetails: vi.fn(async () => details) } }}>
        <StepDetailsSections runId="r1" nodeId="read" visit={1} />
      </ClientProvider>,
    );
  }

  it('adds the Read table detail for a Read table output', async () => {
    show(makeStepDetails({ output: successOutput([{ _row: 2, Invoice_Number: '=1+1', Amount: 1 }]) }));
    await waitFor(() => expect(screen.getByTestId('read-table-summary')).toBeInTheDocument());
    expect(within(screen.getByTestId('read-table-rows')).getByText('=1+1')).toBeInTheDocument();
  });

  it('adds the error detail for a failed Read table step, with the attempt text', async () => {
    show(makeStepDetails({ output: '{"errorCode":"FILE_MACROS"}', attempts: [{ attempt: 1, maxAttempts: null, outcome: 'Failed', startedAt: '2026-01-01T00:00:01Z', completedAt: '2026-01-01T00:00:02Z', errorCategory: 'Validation', errorMessage: 'FILE_MACROS: This workbook contains macros (.xlsm). Save it as .xlsx (Excel Workbook) without macros.' }] }));
    await waitFor(() => expect(screen.getByTestId('read-table-error')).toBeInTheDocument());
    expect(screen.getByTestId('read-table-error')).toHaveTextContent('This workbook contains macros (.xlsm).');
  });

  it('adds nothing for an ordinary output', async () => {
    show(makeStepDetails({ output: '{"ok":true}' }));
    await waitFor(() => expect(screen.getByTestId('drawer-step-output')).toBeInTheDocument());
    expect(screen.queryByTestId('read-table-summary')).toBeNull();
  });
});
