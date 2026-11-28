/**
 * File: ITablePreviewClient.ts
 * Added 2026-11-27 (build-tabular-file-reading, T4). The seam for Workflow Studio's "Try with a sample file" panel:
 * `POST /api/v1/projects/{projectId}/table-preview` (multipart: an `options` JSON part and a `file` part). The server reads
 * the file with the same reader and caps as the Read table step, stores nothing and returns the first 20 rows, the columns
 * with their binding field names, and either the file facts or a plain error. A file problem is a normal answer with `error`
 * set; refusals of the request itself (too many previews, too large, no permission) are thrown as an `ApiError`.
 */

/** One column of the sample: the header text, the binding-safe field name and the type. */
export interface TablePreviewColumn {
  readonly field: string;
  readonly header: string;
  readonly type: string;
  readonly index: number;
}

/** One row the reader skipped (only when "If a row has a problem" is Skip). */
export interface TablePreviewSkippedRow {
  readonly row: number;
  readonly code: string;
  readonly message: string;
}

/** Facts about the sample file. The server never returns a file name. */
export interface TablePreviewFile {
  readonly format: string;
  readonly sheets: readonly { readonly name: string; readonly hidden: boolean }[];
  readonly sheet: string | null;
  readonly delimiter: string | null;
  readonly encoding: string | null;
  readonly dateSystem: string | null;
}

/** A problem with the file itself: a stable code, the plain text, and the row and column when they apply. */
export interface TablePreviewError {
  readonly code: string;
  readonly message: string;
  readonly row: number | null;
  readonly column: string | number | null;
}

/** The 200 answer of the preview route. */
export interface TablePreviewResult {
  readonly columns: readonly TablePreviewColumn[];
  /** The first 20 rows; each is `{ _row, <field>: value }`; values are cut at 1,000 characters. */
  readonly rows: readonly Readonly<Record<string, unknown>>[];
  readonly rowCount: number;
  readonly truncated: boolean;
  readonly skipped: readonly TablePreviewSkippedRow[];
  readonly skippedCount: number;
  readonly file: TablePreviewFile | null;
  readonly error: TablePreviewError | null;
}

/** The step options sent as the `options` part: the step's property names, with string, number, boolean or null values. */
export type TablePreviewOptions = Readonly<Record<string, string | number | boolean | null>>;

/** The largest file the preview accepts, in bytes (16 MiB; the server's own cap). */
export const TABLE_PREVIEW_MAX_FILE_BYTES = 16 * 1024 * 1024;

/** Reads a sample file through the Platform API without storing it. */
export interface ITablePreviewClient {
  /**
   * Previews a local file with the step's options.
   * @param projectId The workflow's project.
   * @param file The sample file chosen in the browser.
   * @param options The step's option properties.
   * @param signal Optional abort signal.
   * @returns The preview; a file problem comes back with `error` set.
   * @throws ApiError for a refused request (see `tablePreviewErrorText` for the wording).
   */
  preview(projectId: string, file: File, options: TablePreviewOptions, signal?: AbortSignal): Promise<TablePreviewResult>;
}
