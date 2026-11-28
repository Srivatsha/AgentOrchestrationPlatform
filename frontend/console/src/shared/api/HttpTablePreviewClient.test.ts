/**
 * File: HttpTablePreviewClient.test.ts
 * Added 2026-11-27 (build-tabular-file-reading, T4). Exercises the REAL `HttpTablePreviewClient` against mocked network responses (MSW):
 * the route, a multipart body of exactly two parts (`options` JSON text and `file`), the neutral file name (the author's own
 * file name is never sent), a file over 16 MB refused before anything is sent, a file problem returned as a normal answer with
 * `error`, and the plain wording of every refusal status and code.
 */
import { describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { ApiError } from './errors';
import { HttpTablePreviewClient } from './HttpTablePreviewClient';
import { TABLE_PREVIEW_MAX_FILE_BYTES } from './ITablePreviewClient';
import { mockServer } from './mocks/server';
import { tablePreviewErrorText } from './tablePreviewErrors';

const client = new HttpTablePreviewClient();
const P = '11111111-0000-0000-0000-000000000001';

const OK = { columns: [{ field: 'Invoice_Number', header: 'Invoice Number', type: 'text', index: 1 }], rows: [{ _row: 2, Invoice_Number: 'A1' }], rowCount: 1, truncated: false, skipped: [], skippedCount: 0, file: { format: 'csv', sheets: [], sheet: null, delimiter: 'comma', encoding: 'utf-8', dateSystem: null }, error: null };

describe('HttpTablePreviewClient (real client, mocked network)', () => {
  it('posts two parts, options as JSON text and the file under a neutral name', async () => {
    let raw = '';
    let contentType: string | null = null;
    const appended: unknown[][] = [];
    const original = FormData.prototype.append;
    const append = vi.spyOn(FormData.prototype, 'append').mockImplementation(function (this: FormData, ...args: Parameters<FormData['append']>) {
      appended.push(args as unknown[]);
      return original.apply(this, args);
    });
    mockServer.use(
      http.post(`/api/v1/projects/${P}/table-preview`, async ({ request }) => {
        contentType = request.headers.get('content-type');
        raw = await request.text();
        return HttpResponse.json(OK);
      }),
    );
    const file = new File(['Invoice Number\nA1\n'], 'secret-invoices.csv', { type: 'text/csv' });
    const result = await client.preview(P, file, { Format: 'csv', HeaderRow: 1, SkipEmptyRows: true });
    expect(contentType).toMatch(/^multipart\/form-data; boundary=/);
    // Read the raw multipart text: exactly two parts, named options and file, in that order.
    expect([...raw.matchAll(/Content-Disposition: form-data; name="([^"]+)"/gi)].map((m) => m[1])).toEqual(['options', 'file']);
    expect(raw).toContain(JSON.stringify({ Format: 'csv', HeaderRow: 1, SkipEmptyRows: true }));
    // jsdom's File is not Node's, so the wire body here carries a placeholder part; the neutral name is asserted on the form itself.
    expect(appended).toEqual([['options', JSON.stringify({ Format: 'csv', HeaderRow: 1, SkipEmptyRows: true })], ['file', file, 'sample']]);
    expect(raw).not.toContain('secret-invoices');
    append.mockRestore();
    expect(result.columns[0].field).toBe('Invoice_Number');
  });

  it('returns a file problem as a normal answer with error set', async () => {
    mockServer.use(
      http.post(`/api/v1/projects/${P}/table-preview`, () =>
        HttpResponse.json({ ...OK, columns: [], rows: [], rowCount: 0, error: { code: 'ROW_COLUMN_COUNT', message: 'Row 12 has 9 columns; the header has 8.', row: 12, column: null } }),
      ),
    );
    const result = await client.preview(P, new File(['x'], 'a.csv'), {});
    expect(result.error?.code).toBe('ROW_COLUMN_COUNT');
    expect(result.columns).toEqual([]);
  });

  it('refuses a file over 16 MB before sending anything', async () => {
    let called = false;
    mockServer.use(
      http.post(`/api/v1/projects/${P}/table-preview`, () => {
        called = true;
        return HttpResponse.json(OK);
      }),
    );
    const big = new File([new Uint8Array(1)], 'big.xlsx');
    Object.defineProperty(big, 'size', { value: TABLE_PREVIEW_MAX_FILE_BYTES + 1 });
    const error = await client.preview(P, big, {}).catch((e) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect(tablePreviewErrorText(error)).toBe('The file is larger than 16 MB.');
    expect(called).toBe(false);
  });

  it.each([
    [400, 'PREVIEW_BAD_REQUEST', 'The preview request was not understood. Choose the file again.'],
    [400, 'PREVIEW_OPTIONS_TOO_LARGE', 'The step settings are too large to preview.'],
    [400, 'PREVIEW_OPTIONS_INVALID', 'One of the step settings is not valid for a preview.'],
    [403, undefined, 'You do not have permission to preview files in this project.'],
    [404, undefined, 'This project was not found.'],
    [408, 'PREVIEW_UPLOAD_TIMEOUT', 'The upload took too long. Try again.'],
    [413, 'PREVIEW_TOO_LARGE', 'The file is larger than 16 MB.'],
    [413, 'PREVIEW_FILE_TOO_LARGE', 'The file is larger than 16 MB.'],
    [429, 'PREVIEW_RATE_LIMITED', 'Too many previews; try again in a minute.'],
    [429, 'PREVIEW_BUSY', 'Another preview is running; try again in a few seconds.'],
    [503, undefined, 'The preview is not available right now. Try again later.'],
  ])('words a %s %s refusal plainly', async (status, code, text) => {
    mockServer.use(http.post(`/api/v1/projects/${P}/table-preview`, () => HttpResponse.json({ title: 'x', ...(code ? { code } : {}) }, { status })));
    const error = await client.preview(P, new File(['x'], 'a.csv'), {}).catch((e) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(status);
    expect(tablePreviewErrorText(error)).toBe(text);
  });

  it('gives a generic sentence for anything else', () => {
    expect(tablePreviewErrorText(new Error('boom'))).toBe('The preview failed. Try again.');
    expect(tablePreviewErrorText(new ApiError('x', 500, 'unknown'))).toBe('The preview failed. Try again.');
  });
});
