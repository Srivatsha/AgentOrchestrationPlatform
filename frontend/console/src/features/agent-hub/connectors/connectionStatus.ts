/**
 * File: connectionStatus.ts
 * Added 2026-11-20 (build-console-polish). The wording of a connection's ONE status line, in plain words: which version is in use
 * by tools, whether a draft is saved and waiting for a second person, whether edits are unsaved. The server calls these
 * "revisions"; the page says "version" and keeps the word revision for Advanced. Pure function, tested without a screen. It only
 * decides what to say: permissions and the approval rule stay with the server and the existing controls.
 * Updated 2026-11-20 (part 2a): `connectionChip` gives the short chip for the page header.
 */
import type { StatusLineTone } from '@/shared/ui';

/** What the status line needs to know about a connection. */
export interface ConnectionStatusInput {
  /** The number of the version tools use, or null when none is active. */
  readonly active: number | null;
  /** The number of the draft version, or null when there is none. */
  readonly draft: number | null;
  /** The form holds changes that are not saved. */
  readonly dirty: boolean;
  readonly archived: boolean;
  /** The caller may change the connection. */
  readonly canEdit: boolean;
  /** An owned connection (created through the wizard) goes through approval rather than a plain activation. */
  readonly owned: boolean;
}

/**
 * Works out the status line of a connection.
 * @param i See {@link ConnectionStatusInput}.
 * @returns The tone and the sentence, for example `Active v1 · in use by tools · your changes become v2 when you save`.
 * @remarks
 * Steps:
 * 1. Archived wins. With no active version the line starts "Not active yet" and says whether a draft is waiting for a second person.
 * 2. With an active version and a draft: unsaved edits warn; a saved draft says the active version stays in use until the draft is approved or activated.
 * 3. With only an active version: a viewer sees "view only"; an editor sees what saving will make next, or that edits are unsaved.
 */
export function connectionStatus(i: ConnectionStatusInput): { tone: StatusLineTone; text: string } {
  const verb = i.owned ? 'approve' : 'activate';
  if (i.archived) return { tone: 'neutral', text: 'Archived · tools that used it stopped running' };
  if (i.active === null) {
    if (i.draft === null) return { tone: 'warning', text: 'Not active yet · no version is in use, so tools cannot use this connection' };
    return i.dirty
      ? { tone: 'warning', text: `Not active yet · draft v${i.draft} has unsaved changes` }
      : { tone: 'warning', text: `Not active yet · draft v${i.draft} is waiting for a second person to ${verb} it` };
  }
  if (i.draft !== null) {
    return i.dirty
      ? { tone: 'warning', text: `Draft v${i.draft} · unsaved changes` }
      : { tone: 'info', text: `Draft v${i.draft} saved · v${i.active} stays in use until a second person ${verb}s it` };
  }
  if (!i.canEdit) return { tone: 'neutral', text: `Active v${i.active} · in use by tools · view only` };
  return i.dirty
    ? { tone: 'warning', text: `Active v${i.active} · unsaved changes become v${i.active + 1} when you save` }
    : { tone: 'success', text: `Active v${i.active} · in use by tools · your changes become v${i.active + 1} when you save` };
}

/**
 * Works out the short chip beside a connection's title.
 * @param i The same facts as {@link connectionStatus} (the caller sets `dirty` only for someone who can edit).
 * @returns The tone and label: `Archived`, `Draft v2 · unsaved changes`, `Draft v2 · waiting for approval` (owned) or `Draft v2 · not activated`, `Active · v1` (with `· unsaved changes`), or `Not active yet`.
 * @remarks Steps: archived wins; a draft is named with its state (unsaved, else waiting for a second person); with no draft an active version is `Active · vN`; with neither the connection is not active yet.
 */
export function connectionChip(i: Pick<ConnectionStatusInput, 'active' | 'draft' | 'dirty' | 'archived' | 'owned'>): { tone: StatusLineTone; label: string } {
  if (i.archived) return { tone: 'neutral', label: 'Archived' };
  if (i.draft !== null) {
    if (i.dirty) return { tone: 'warning', label: `Draft v${i.draft} · unsaved changes` };
    return i.owned ? { tone: 'warning', label: `Draft v${i.draft} · waiting for approval` } : { tone: 'info', label: `Draft v${i.draft} · not activated` };
  }
  if (i.active !== null) return i.dirty ? { tone: 'warning', label: `Active · v${i.active} · unsaved changes` } : { tone: 'success', label: `Active · v${i.active}` };
  return { tone: 'warning', label: 'Not active yet' };
}
