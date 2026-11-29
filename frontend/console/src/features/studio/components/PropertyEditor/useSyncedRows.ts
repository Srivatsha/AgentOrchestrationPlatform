// File: useSyncedRows.ts
// Local row state for the list editors of the work queue steps (build-queue-dispatch). A list property is stored as one JSON text, which cannot hold a row whose name is still
// blank, so the editors keep their rows in state while the author types and write the JSON text on every change. When the stored text changes from outside (undo, an AI edit, a
// paste in the JSON view) and no longer equals what the rows would write, the rows are re-read from the text.

import { useEffect, useRef, useState } from 'react';

/**
 * Keeps editable rows in step with the property text they serialise to.
 * @param text The stored property text.
 * @param read Turns the text into rows, or null when it cannot be shown as rows.
 * @param write Turns rows into the text to store.
 * @returns The rows and a setter that updates the rows and returns the text to store (the caller passes it to onPropertyChange).
 * @remarks Steps: start from the rows read from the text; after each render, if the rows no longer serialise to the stored text, re-read them from it (an outside change); the setter replaces the rows and returns their serialisation.
 */
export function useSyncedRows<R>(text: string, read: (text: string) => R[] | null, write: (rows: readonly R[]) => string): { rows: R[]; update: (next: R[]) => string } {
  const [rows, setRows] = useState<R[]>(() => read(text) ?? []);
  const readRef = useRef(read);
  const writeRef = useRef(write);
  readRef.current = read;
  writeRef.current = write;

  useEffect(() => {
    if (writeRef.current(rows) !== text) {
      const fresh = readRef.current(text);
      if (fresh) setRows(fresh);
    }
    // Only an outside change of the stored text matters here; the rows are the source while the author types.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);

  return {
    rows,
    update: (next: R[]) => {
      setRows(next);
      return write(next);
    },
  };
}
