// File: RecentVersionsDialog.tsx
// Studio's deliberately small "restore a recent version of my draft" dialog, opened from the toolbar's
// More menu. It lists the latest few saves and restores one as a NEW draft version (an old version is
// never modified), loading it into the editor. Everything else about versions (compare, view, promote,
// the full history) lives on the workflow's release page; this keeps only the one editing-time need.
// It reuses the existing restore client call, so there is one restore behaviour in the product.

import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Dialog } from '../../../components/Dialog';
import { ApiError } from '../../../api/errors';
import { authorLabel, formatWhen } from '../../../release/components/versionFormat';
import type { IVersionsClient, VersionDetail, VersionSummary } from '../../api/versionsClient';

/** How many recent versions the dialog offers. */
export const RECENT_VERSION_COUNT = 8;

/** Props for {@link RecentVersionsDialog}. */
export interface RecentVersionsDialogProps {
  readonly workflowId: string;
  readonly client: IVersionsClient;
  /** True when the editor holds unsaved edits; restoring warns that they will be replaced. */
  readonly hasUnsavedChanges: boolean;
  /** Receives the restored (new, head) version so the page loads it into the editor. */
  readonly onRestored: (detail: VersionDetail) => void;
  readonly onClose: () => void;
}

/**
 * Lists the most recent saved versions and restores one on confirmation.
 * @param props See {@link RecentVersionsDialogProps}.
 * @returns The dialog.
 * @remarks
 * Steps:
 * 1. Load the version list (newest first) and show the first {@link RECENT_VERSION_COUNT}.
 * 2. "Restore" asks for confirmation (naming unsaved edits that would be replaced).
 * 3. Confirming calls the Registry's restore, then hands the new draft to the page and closes.
 */
export function RecentVersionsDialog({ workflowId, client, hasUnsavedChanges, onRestored, onClose }: RecentVersionsDialogProps) {
  const [versions, setVersions] = useState<VersionSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirmId, setConfirmId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let cancelled = false;
    client
      .listVersions(workflowId)
      .then((list) => {
        if (!cancelled) setVersions(list.slice(0, RECENT_VERSION_COUNT));
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError || err instanceof Error ? err.message : 'Could not load versions.');
      });
    return () => {
      cancelled = true;
    };
  }, [client, workflowId]);

  /** Restores one version as a new draft, then closes. */
  async function restore(v: VersionSummary): Promise<void> {
    setBusy(true);
    setError(null);
    try {
      const restored = await client.restoreVersion(workflowId, v.versionId);
      onRestored(restored);
      onClose();
    } catch (err) {
      setError(err instanceof ApiError || err instanceof Error ? err.message : 'Could not restore that version.');
      setBusy(false);
    }
  }

  return (
    <Dialog title="Restore a recent version" onClose={onClose}>
      <div className="flex flex-col gap-3 text-sm" data-testid="recent-versions">
        <p className="text-xs text-ink-soft">
          Restoring saves that version as a new draft and opens it here. Nothing live changes.{' '}
          <Link to={`/release/workflows/${encodeURIComponent(workflowId)}?tab=versions`} className="text-accent underline">
            Full history, compare and promote
          </Link>
        </p>
        {error && (
          <p role="alert" className="text-xs text-danger">
            {error}
          </p>
        )}
        {!versions && !error && <p className="text-xs text-ink-soft">Loading versions…</p>}
        {versions && versions.length === 0 && <p className="text-xs text-ink-muted">No versions yet. Save a version and it will appear here.</p>}
        {versions && versions.length > 0 && (
          <ul className="space-y-1.5" aria-label="Recent versions">
            {versions.map((v) => (
              <li key={v.versionId} className="rounded-sm border border-line bg-surface p-2 text-xs" data-testid={`recent-version-${v.versionNumber}`}>
                <div className="flex flex-wrap items-center gap-x-2">
                  <span className="font-semibold text-ink">v{v.versionNumber}</span>
                  {v.isHead && <span className="text-accent">Latest</span>}
                  <span className="text-ink-soft">{formatWhen(v.createdAtUtc)}</span>
                  <span className="text-ink-muted">{authorLabel(v.authorDisplayName, v.authorId)}</span>
                  <div className="flex-1" />
                  {confirmId === v.versionId ? (
                    <>
                      <button type="button" disabled={busy} onClick={() => void restore(v)} className="btn-primary px-2 py-0.5 text-xs disabled:opacity-50">
                        Confirm restore
                      </button>
                      <button type="button" disabled={busy} onClick={() => setConfirmId(null)} className="btn-secondary px-2 py-0.5 text-xs">
                        Cancel
                      </button>
                    </>
                  ) : (
                    <button type="button" disabled={busy} onClick={() => setConfirmId(v.versionId)} className="btn-secondary px-2 py-0.5 text-xs">
                      Restore
                    </button>
                  )}
                </div>
                {confirmId === v.versionId && hasUnsavedChanges && (
                  <p className="mt-1 text-warning">Unsaved edits in the editor will be replaced.</p>
                )}
              </li>
            ))}
          </ul>
        )}
      </div>
    </Dialog>
  );
}
