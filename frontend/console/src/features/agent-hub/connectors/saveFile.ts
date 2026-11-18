/**
 * File: saveFile.ts
 * Added 2026-11-18 (build-connector-framework). Hands a text or a Blob to the browser as a file download (a manifest
 * export, an artifact). It makes a temporary object URL and clicks a temporary link, then releases both. The file
 * name is built by the caller from ids and numbers only, never from server-supplied display text.
 */

/**
 * Saves a Blob as a file.
 * @param filename The suggested file name.
 * @param blob The content.
 * @remarks Steps: create an object URL; click a hidden anchor with `download`; remove the anchor; revoke the URL.
 */
export function saveBlob(filename: string, blob: Blob): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  a.rel = 'noopener';
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}

/**
 * Saves text as a JSON file.
 * @param filename The suggested file name.
 * @param text The JSON text.
 */
export function saveJsonText(filename: string, text: string): void {
  saveBlob(filename, new Blob([text], { type: 'application/json' }));
}
