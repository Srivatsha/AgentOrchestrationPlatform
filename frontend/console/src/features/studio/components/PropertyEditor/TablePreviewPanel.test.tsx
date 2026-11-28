/**
 * File: TablePreviewPanel.test.tsx
 * Added 2026-11-27 (build-tabular-file-reading, T4). Tests the sample-file preview panel with a faked `ITablePreviewClient` (never the network):
 * the request carries the project, the chosen file and the options built from the step; the local file name is shown but is not in the
 * request options; a file over 16 MB is refused in the browser without a call; the result shows the status line, the first rows with
 * `{{item.Field}}` and a type badge, the skipped rows and the sheet dropdown; a file problem shows the step's own text with its hint;
 * every refusal status is worded plainly; and cell values appear as plain text (no HTML is built from them).
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { ApiError } from '@/shared/api/errors';
import type { ITablePreviewClient, TablePreviewResult } from '@/shared/api/ITablePreviewClient';
import { TablePreviewPanel } from './TablePreviewPanel';

const RESULT: TablePreviewResult = {
  columns: [
    { field: 'Invoice_Number', header: 'Invoice Number', type: 'text', index: 1 },
    { field: 'Amount', header: 'Amount', type: 'number', index: 2 },
  ],
  rows: [
    { _row: 2, Invoice_Number: 'A-1', Amount: 10.5 },
    { _row: 3, Invoice_Number: '=1+1', Amount: null },
    { _row: 4, Invoice_Number: '<b>x</b>', Amount: 3 },
  ],
  rowCount: 128,
  truncated: false,
  skipped: [{ row: 12, code: 'ROW_COLUMN_COUNT', message: 'Row 12 has 9 columns; the header has 8.' }],
  skippedCount: 3,
  file: { format: 'xlsx', sheets: [{ name: 'Invoices', hidden: false }, { name: 'Notes', hidden: false }, { name: 'Old', hidden: true }], sheet: 'Invoices', delimiter: null, encoding: null, dateSystem: '1900' },
  error: null,
};

/** Renders the panel over a client replying with the given answers in turn (the last repeats; an Error reply is thrown). */
function setup(replies: Array<TablePreviewResult | Error>) {
  let i = 0;
  const client: ITablePreviewClient = {
    preview: vi.fn(async () => {
      const r = replies[Math.min(i++, replies.length - 1)];
      if (r instanceof Error) throw r;
      return r;
    }),
  };
  const onResult = vi.fn();
  const onSheetPick = vi.fn();
  const buildOptions = vi.fn((overrides?: Readonly<Record<string, string>>) => ({ Format: 'auto', ...(overrides ?? {}) }));
  render(<TablePreviewPanel client={client} projectId="p-1" buildOptions={buildOptions} onResult={onResult} onSheetPick={onSheetPick} />);
  return { client, onResult, onSheetPick, buildOptions };
}

/** Chooses a file in the hidden input. */
function choose(file: File) {
  fireEvent.change(screen.getByTestId('table-preview-file'), { target: { files: [file] } });
}

describe('TablePreviewPanel', () => {
  it('says the file stays on this computer and accepts only .csv and .xlsx', () => {
    setup([RESULT]);
    expect(screen.getByText('The file stays on this computer except for the check, and nothing is saved.')).toBeInTheDocument();
    expect(screen.getByTestId('table-preview-file')).toHaveAttribute('accept', '.csv,.xlsx');
  });

  it('sends the project, the file and the options, and shows the status line with the local file name', async () => {
    const { client, onResult } = setup([RESULT]);
    const file = new File(['x'], 'invoices.xlsx');
    choose(file);
    await waitFor(() => expect(screen.getByTestId('table-preview-status')).toBeInTheDocument());
    expect(client.preview).toHaveBeenCalledWith('p-1', file, { Format: 'auto' });
    expect(screen.getByTestId('table-preview-status')).toHaveTextContent('invoices.xlsx · Excel · sheet Invoices (2 more sheets) · 128 rows · 3 skipped');
    expect(onResult).toHaveBeenLastCalledWith(RESULT);
  });

  it('shows each column with its binding name and type badge, and the rows as plain text', async () => {
    setup([RESULT]);
    choose(new File(['x'], 'a.xlsx'));
    const table = await screen.findByTestId('table-preview-table');
    expect(within(table).getByText('{{item.Invoice_Number}}')).toBeInTheDocument();
    expect(screen.getByTestId('table-preview-type-Amount')).toHaveTextContent('Number');
    expect(within(table).getByText('=1+1')).toBeInTheDocument();
    expect(within(table).getByText('<b>x</b>')).toBeInTheDocument();
    expect(table.querySelector('b')).toBeNull();
    expect(table.querySelector('a')).toBeNull();
  });

  it('lists the skipped rows', async () => {
    setup([RESULT]);
    choose(new File(['x'], 'a.xlsx'));
    const skipped = await screen.findByTestId('table-preview-skipped');
    expect(skipped).toHaveTextContent('Row 12');
    expect(skipped).toHaveTextContent('Row 12 has 9 columns; the header has 8.');
  });

  it('fills the Sheet field from the sheet dropdown and checks again with that sheet', async () => {
    const { client, onSheetPick } = setup([RESULT]);
    choose(new File(['x'], 'a.xlsx'));
    const select = await screen.findByTestId('table-preview-sheet');
    fireEvent.change(select, { target: { value: 'Notes' } });
    expect(onSheetPick).toHaveBeenCalledWith('Notes');
    await waitFor(() => expect(client.preview).toHaveBeenCalledTimes(2));
    expect(vi.mocked(client.preview).mock.calls[1][2]).toEqual({ Format: 'auto', Sheet: 'Notes' });
  });

  it('refuses a file over 16 MB in the browser, without calling the server', async () => {
    const { client } = setup([RESULT]);
    const big = new File(['x'], 'big.csv');
    Object.defineProperty(big, 'size', { value: 16 * 1024 * 1024 + 1 });
    choose(big);
    expect(await screen.findByTestId('table-preview-request-error')).toHaveTextContent('The file is larger than 16 MB.');
    expect(client.preview).not.toHaveBeenCalled();
  });

  it('shows a file problem with the step text, its hint and its code', async () => {
    const failing: TablePreviewResult = { ...RESULT, columns: [], rows: [], rowCount: 0, file: null, error: { code: 'ROW_COLUMN_COUNT', message: 'Row 12 has 9 columns; the header has 8.', row: 12, column: null } };
    const { onResult } = setup([failing]);
    choose(new File(['x'], 'a.csv'));
    const box = await screen.findByTestId('table-preview-file-error');
    expect(box).toHaveTextContent('Row 12 has 9 columns; the header has 8.');
    expect(box).toHaveTextContent('Skip the row and list it in the result');
    expect(box).toHaveTextContent('ROW_COLUMN_COUNT');
    expect(onResult).toHaveBeenLastCalledWith(null);
  });

  it.each([
    [429, 'PREVIEW_RATE_LIMITED', 'Too many previews; try again in a minute.'],
    [429, 'PREVIEW_BUSY', 'Another preview is running; try again in a few seconds.'],
    [413, 'PREVIEW_TOO_LARGE', 'The file is larger than 16 MB.'],
    [403, null, 'You do not have permission to preview files in this project.'],
    [404, null, 'This project was not found.'],
    [408, 'PREVIEW_UPLOAD_TIMEOUT', 'The upload took too long. Try again.'],
  ])('words a %s refusal (%s) plainly', async (status, code, text) => {
    setup([new ApiError('x', status, status === 403 ? 'forbidden' : status === 404 ? 'not-found' : 'unknown', code)]);
    choose(new File(['x'], 'a.csv'));
    expect(await screen.findByTestId('table-preview-request-error')).toHaveTextContent(text);
  });

  it('checks again with the options as they are now', async () => {
    const { client, buildOptions } = setup([RESULT]);
    choose(new File(['x'], 'a.xlsx'));
    await screen.findByTestId('table-preview-result');
    buildOptions.mockImplementation(() => ({ Format: 'xlsx' }));
    fireEvent.click(screen.getByRole('button', { name: 'Check again' }));
    await waitFor(() => expect(client.preview).toHaveBeenCalledTimes(2));
    expect(vi.mocked(client.preview).mock.calls[1][2]).toEqual({ Format: 'xlsx' });
  });
});
