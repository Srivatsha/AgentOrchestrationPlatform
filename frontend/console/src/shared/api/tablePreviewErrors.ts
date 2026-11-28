/**
 * File: tablePreviewErrors.ts
 * Added 2026-11-27 (build-tabular-file-reading, T4). The plain wording of every refusal of the table preview route, keyed on the
 * ProblemDetails `code` the server sends (and, when there is no code, on the HTTP status). One place, so the panel and its tests
 * agree. Never shows server internals: an unknown failure gets a generic sentence.
 */
import { ApiError } from './errors';

/** The sentence shown for each stable code. */
const TEXT_BY_CODE: Readonly<Record<string, string>> = {
  PREVIEW_BAD_REQUEST: 'The preview request was not understood. Choose the file again.',
  PREVIEW_OPTIONS_TOO_LARGE: 'The step settings are too large to preview.',
  PREVIEW_OPTIONS_INVALID: 'One of the step settings is not valid for a preview.',
  PREVIEW_UPLOAD_TIMEOUT: 'The upload took too long. Try again.',
  PREVIEW_TOO_LARGE: 'The file is larger than 16 MB.',
  PREVIEW_FILE_TOO_LARGE: 'The file is larger than 16 MB.',
  PREVIEW_RATE_LIMITED: 'Too many previews; try again in a minute.',
  PREVIEW_BUSY: 'Another preview is running; try again in a few seconds.',
};

/**
 * Words a failed preview request for the author.
 * @param error What the client threw (anything).
 * @returns One plain sentence.
 * @remarks Steps: an ApiError with a known code uses that code's sentence (an invalid-options answer appends the first listed problem); else 403 says the user may not use previews, 404 says the project was not found, 408 and 413 and 429 fall back to the code-less wording, 503 says the preview is unavailable; a network error keeps its own message; anything else gets a generic sentence.
 */
export function tablePreviewErrorText(error: unknown): string {
  if (!(error instanceof ApiError)) return 'The preview failed. Try again.';
  if (error.kind === 'network') return error.message;
  if (error.code && TEXT_BY_CODE[error.code]) {
    const base = TEXT_BY_CODE[error.code];
    return error.code === 'PREVIEW_OPTIONS_INVALID' && error.errors.length > 0 ? `${base} ${error.errors[0].message}` : base;
  }
  switch (error.status) {
    case 403:
      return 'You do not have permission to preview files in this project.';
    case 404:
      return 'This project was not found.';
    case 408:
      return TEXT_BY_CODE.PREVIEW_UPLOAD_TIMEOUT;
    case 413:
      return TEXT_BY_CODE.PREVIEW_TOO_LARGE;
    case 429:
      return TEXT_BY_CODE.PREVIEW_RATE_LIMITED;
    case 503:
      return 'The preview is not available right now. Try again later.';
    default:
      return 'The preview failed. Try again.';
  }
}
