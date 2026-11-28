/**
 * File: QueueExportButton.tsx
 * Added 2026-11-28 (build-queue-dispatch). The "Export CSV" button of Runs > Work queues. It downloads the queue's items with the list's current Status, Batch and Category filters
 * through the authenticated API client (a blob download; never a plain link, which would carry no token), shows a plain error message when the export fails, and a note when the
 * server says it cut the file at its row cap (header X-Export-Truncated): "Only the first 10,000 items were exported." The file name is fixed, never built from server text.
 */
import { useState } from 'react';
import { saveBlob } from '@/features/agent-hub/connectors/saveFile';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { QueueItemFilter, QueueItemStatus } from '@/shared/api/IQueueClient';
import { Button } from '@/shared/ui';

/** The fixed file name of the export. */
export const EXPORT_FILE_NAME = 'work-queue-items.csv';

/** The note shown when the server truncated the export. */
export const EXPORT_TRUNCATED_NOTE = 'Only the first 10,000 items were exported.';

/**
 * Turns a failed export into a sentence.
 * @param e The thrown value.
 * @returns 403 names the missing permission to view; 404 says the queue is gone; anything else the server's message or a generic one.
 */
function exportFailureText(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.status === 403) return 'You do not have permission to export this queue’s items.';
    if (e.status === 404) return 'This work queue no longer exists, or it is not one you can read.';
    return `The export failed. ${e.message}`;
  }
  return 'The export failed.';
}

/**
 * The export button with its status line.
 * @param queueId The work queue.
 * @param status The list's current status filter.
 * @param filter The list's current batch and category filters.
 * @remarks
 * Steps:
 * 1. On click, clear the old note and error and ask the client for the CSV with the current filters.
 * 2. On success save the blob under the fixed name; when the server reports truncation show the note.
 * 3. On failure show the error text in an alert; the button is usable again.
 */
export function QueueExportButton({ queueId, status, filter }: { queueId: string; status: QueueItemStatus | null; filter: QueueItemFilter }) {
  const { queueClient } = useClients();
  const [busy, setBusy] = useState(false);
  const [truncated, setTruncated] = useState(false);
  const [error, setError] = useState<string | null>(null);

  /** Runs the export. */
  async function run() {
    setBusy(true);
    setError(null);
    setTruncated(false);
    try {
      const result = await queueClient.exportItems(queueId, status, filter);
      saveBlob(EXPORT_FILE_NAME, result.blob);
      setTruncated(result.truncated);
    } catch (e) {
      setError(exportFailureText(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-col items-end gap-1">
      <Button size="sm" disabled={busy} onClick={() => void run()}>
        {busy ? 'Exporting…' : 'Export CSV'}
      </Button>
      {truncated && (
        <p className="text-xs text-warning" role="status" data-testid="export-truncated">
          {EXPORT_TRUNCATED_NOTE}
        </p>
      )}
      {error && (
        <p className="text-xs text-danger" role="alert" data-testid="export-error">
          {error}
        </p>
      )}
    </div>
  );
}
