/**
 * File: versionStatus.ts
 * Added 2026-11-20 (build-console-polish). The wording of the ONE status line and of the reasons beside Save and Publish, for any
 * object that has published versions and a draft (an agent, a tool). Pure functions, so the five states the owner cares about
 * (nothing saved, draft with unsaved edits, draft saved, draft waiting for a second person, published) are tested without a
 * screen. It decides only what to SAY; whether an action is allowed stays with the permission checks and the server.
 * Updated 2026-11-20 (owner redesign): `versionChip` gives the short chip for a page header.
 * Internal words (revision, definition version, manifest, row version) never appear here.
 */
import type { StatusLineTone } from './StatusLine';

/** What the status line needs to know. */
export interface VersionStatusInput {
  /** The latest published version number, or null when nothing is published. */
  readonly published: number | null;
  /** The draft's version number, or null when there is no draft. */
  readonly draft: number | null;
  /** The form holds changes that are not saved. */
  readonly dirty: boolean;
  /** The object is archived. */
  readonly archived: boolean;
  /** The caller may edit (holds the manage permission). */
  readonly canEdit: boolean;
  /** The caller may publish (optional; when set without `canEdit`, the line says so instead of "view only"). */
  readonly canPublish?: boolean;
  /** The server refused to publish because a different person must publish it (maker-checker). */
  readonly waitingForOther: boolean;
}

/** The status line's tone and sentence. */
export interface VersionStatus {
  readonly tone: StatusLineTone;
  readonly text: string;
}

/**
 * Works out the status line.
 * @param i See {@link VersionStatusInput}.
 * @returns The tone and the sentence, for example `Published v1 · your changes become v2 when you save`.
 * @remarks
 * Steps:
 * 1. Archived wins: neutral, read only. A caller who cannot edit sees a neutral "view only" line (or, holding publish permission, "you can publish, not edit") for the draft or the published version.
 * 2. A draft the server said needs a second person (and nothing unsaved) is a warning: "waiting for approval by someone else".
 * 3. Any other draft is "unsaved changes" (warning) or "saved" (info), saying whether a published version stays live meanwhile.
 * 4. With no draft, a published version says what saving will make next (success), or that edits are unsaved (warning).
 * 5. With neither, the object is new: nothing saved yet.
 */
export function versionStatus(i: VersionStatusInput): VersionStatus {
  const p = i.published;
  const d = i.draft;
  if (i.archived) return { tone: 'neutral', text: p !== null ? `Archived · v${p} stays readable, nothing can be changed` : 'Archived · nothing can be changed' };
  if (!i.canEdit) {
    if (d !== null && i.canPublish) return { tone: 'neutral', text: `Draft v${d} · you can publish, not edit` };
    if (d !== null) return { tone: 'neutral', text: `Draft v${d} · view only` };
    return { tone: 'neutral', text: p !== null ? `Published v${p} · view only` : 'No versions yet · view only' };
  }
  if (d !== null) {
    if (i.waitingForOther && !i.dirty) return { tone: 'warning', text: `Draft v${d} · waiting for approval by someone else` };
    if (i.dirty) return { tone: 'warning', text: `Draft v${d} · unsaved changes` };
    return { tone: 'info', text: `Draft v${d} saved · ${p !== null ? `v${p} stays published until this is published` : 'not published yet'}` };
  }
  if (p !== null) {
    return i.dirty ? { tone: 'warning', text: `Published v${p} · unsaved changes become v${p + 1} when you save` } : { tone: 'success', text: `Published v${p} · your changes become v${p + 1} when you save` };
  }
  return i.dirty ? { tone: 'warning', text: 'New · unsaved. Save to keep it as a draft' } : { tone: 'neutral', text: 'New · nothing saved yet' };
}

/** The short chip beside a page title: a tone and a label such as `Published · v1`. */
export interface VersionChip {
  readonly tone: StatusLineTone;
  readonly label: string;
}

/**
 * Works out the status chip shown beside the title of an agent or tool page.
 * @param i See {@link VersionStatusInput}.
 * @returns The tone and a short label: `Published · v1`, `Draft v2 · not published`, `Draft v2 · unsaved changes`, `Draft v2 · waiting for approval`, `Archived`, `New · not saved`.
 * @remarks
 * Steps:
 * 1. Archived wins. 2. A draft is named with its state (waiting, unsaved, or saved but not published). 3. With no draft, a published version is "Published · vN" (with "unsaved changes" when the form is dirty).
 * 4. With neither, the object is new. A viewer who cannot edit sees the same labels without the unsaved wording.
 */
export function versionChip(i: VersionStatusInput): VersionChip {
  const p = i.published;
  const d = i.draft;
  if (i.archived) return { tone: 'neutral', label: 'Archived' };
  const dirty = i.canEdit && i.dirty;
  if (d !== null) {
    if (i.waitingForOther && !dirty) return { tone: 'warning', label: `Draft v${d} · waiting for approval` };
    if (dirty) return { tone: 'warning', label: `Draft v${d} · unsaved changes` };
    return { tone: 'info', label: `Draft v${d} · not published` };
  }
  if (p !== null) return dirty ? { tone: 'warning', label: `Published · v${p} · unsaved changes` } : { tone: 'success', label: `Published · v${p}` };
  return dirty ? { tone: 'warning', label: 'New · unsaved' } : { tone: 'neutral', label: 'New · not saved' };
}

/**
 * Why Save is unavailable, if it is.
 * @param dirty The form holds unsaved changes.
 * @returns A short sentence, or null when Save is available.
 */
export function saveBlockedReason(dirty: boolean): string | null {
  return dirty ? null : 'No changes to save';
}

/**
 * Why Publish is unavailable, if it is.
 * @param hasDraft A saved draft exists.
 * @param dirty The form holds unsaved changes.
 * @param verb The action word for the button: 'publish' (agents, tools) or 'activate' (connections).
 * @returns A short phrase that fits beside the button, or null when the action is available. It sends exactly what was saved, so unsaved edits block it.
 */
export function publishBlockedReason(hasDraft: boolean, dirty: boolean, verb: 'publish' | 'activate' = 'publish'): string | null {
  if (dirty) return 'Save your changes first';
  if (!hasDraft) return `Nothing to ${verb} yet`;
  return null;
}
