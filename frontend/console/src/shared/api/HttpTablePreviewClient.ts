/**
 * File: HttpTablePreviewClient.ts
 * Added 2026-11-27 (build-tabular-file-reading, T4). The real `ITablePreviewClient`, against the Platform API's
 * `POST /api/v1/projects/{projectId}/table-preview`. `apiFetch` only sends JSON, so this client sends the multipart request
 * itself, but attaches the bearer token and classifies a failure exactly as every other client does (`ApiError.fromResponse`,
 * so the ProblemDetails `code` extension reaches the caller). The request has exactly two parts: `options` (the step's
 * options as JSON text, no file name) and `file` (the bytes, sent under the neutral name "sample": the author's real file name
 * never leaves the browser).
 */
import { getToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { TABLE_PREVIEW_MAX_FILE_BYTES, type ITablePreviewClient, type TablePreviewOptions, type TablePreviewResult } from './ITablePreviewClient';

/** HTTP-backed `ITablePreviewClient`. */
export class HttpTablePreviewClient implements ITablePreviewClient {
  /**
   * Previews a local file with the step's options.
   * @param projectId The workflow's project.
   * @param file The sample file.
   * @param options The step's option properties.
   * @param signal Optional abort signal.
   * @returns The preview answer (a file problem is in `error`).
   * @throws ApiError PREVIEW_TOO_LARGE-style refusals for a file over 16 MiB (raised here, before anything is sent), network failures, and every non-200 answer.
   * @remarks
   * Steps:
   * 1. Refuse a file over 16 MiB with a 413 `PREVIEW_FILE_TOO_LARGE` error, without sending a byte.
   * 2. Build the form: `options` as JSON text, then `file` under the neutral name "sample". No other part.
   * 3. POST with the bearer token; the browser sets the multipart content type and boundary.
   * 4. A network failure becomes an `ApiError` of kind `network`; a non-2xx answer becomes `ApiError.fromResponse`.
   * 5. Parse and return the JSON body.
   */
  async preview(projectId: string, file: File, options: TablePreviewOptions, signal?: AbortSignal): Promise<TablePreviewResult> {
    if (file.size > TABLE_PREVIEW_MAX_FILE_BYTES) {
      throw new ApiError('The file is larger than 16 MB.', 413, 'unknown', 'PREVIEW_FILE_TOO_LARGE');
    }
    const form = new FormData();
    form.append('options', JSON.stringify(options));
    form.append('file', file, 'sample');

    const headers: Record<string, string> = { Accept: 'application/json' };
    const token = getToken();
    if (token) headers.Authorization = `Bearer ${token}`;

    let response: Response;
    try {
      response = await fetch(`/api/v1/projects/${encodeURIComponent(projectId)}/table-preview`, { method: 'POST', headers, body: form, signal });
    } catch {
      throw new ApiError('Could not reach the server. Check your connection and try again.', null, 'network');
    }
    if (!response.ok) throw await ApiError.fromResponse(response);
    return (await response.json()) as TablePreviewResult;
  }
}
