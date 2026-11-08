// File: VersionHistoryPanel.tsx
// The workflow's version history: every saved version with number, status, author, time and the
// environments it is live in. Per version: View (read-only), Compare (pick two, structured diff),
// Restore (saves that graph as a NEW draft version - an old version is never modified - then loads
// it into the editor) and Promote (hands off to the promotion tab with that version selected).

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '../../api/errors';
import { PERMISSIONS, useHasPermission } from '../../auth/permissions';
import type { IVersionsClient, VersionDetail, VersionSummary } from '../../studio/api/versionsClient';
import type { WorkflowGraph } from '../../studio/domain/types';
import { diffGraphs, type GraphDiff } from '../../studio/domain/versions/graphDiff';
import { GraphDiffView } from './GraphDiffView';
import { ReadOnlyGraphView } from './ReadOnlyGraphView';
import { authorLabel, formatWhen } from './versionFormat';

/** Props for {@link VersionHistoryPanel}. */
export interface VersionHistoryPanelProps {
  readonly client: IVersionsClient;
  readonly workflowId: string;
  /** Changes whenever the editor saved a new version, so the list refreshes itself. */
  readonly refreshKey: string | null;
  /** True when the editor holds edits that are not saved; restore warns that they will be replaced. */
  readonly hasUnsavedChanges: boolean;
  /** Called with the restored (new, head) version so the page can load it into the editor. */
  readonly onRestored: (detail: VersionDetail) => void;
  /** Opens the promotion tab with this version preselected. */
  readonly onPromote: (versionId: string) => void;
}

type Detail =
  | { readonly kind: 'view'; readonly version: VersionSummary; readonly graph: WorkflowGraph }
  | { readonly kind: 'compare'; readonly older: VersionSummary; readonly newer: VersionSummary; readonly diff: GraphDiff };

/** Extracts a displayable message from anything thrown by a client call. */
function messageOf(err: unknown, fallback: string): string {
  return err instanceof ApiError || err instanceof Error ? err.message : fallback;
}

/** The version history tab. */
export function VersionHistoryPanel({ client, workflowId, refreshKey, hasUnsavedChanges, onRestored, onPromote }: VersionHistoryPanelProps) {
  // Restore saves a new draft (workflows.author); Promote hands off to the promotions tab (workflows.promote). UX only.
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  const canPromote = useHasPermission(PERMISSIONS.workflowsPromote);
  const [versions, setVersions] = useState<VersionSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [detail, setDetail] = useState<Detail | null>(null);
  const [compareFrom, setCompareFrom] = useState<VersionSummary | null>(null);
  const [confirmRestoreId, setConfirmRestoreId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      setVersions(await client.listVersions(workflowId));
      setError(null);
    } catch (err) {
      setError(messageOf(err, 'Could not load version history.'));
    }
  }, [client, workflowId]);

  useEffect(() => {
    setDetail(null);
    setCompareFrom(null);
    setConfirmRestoreId(null);
    void load();
  }, [load, refreshKey]);

  /** Opens one version read-only. */
  async function handleView(v: VersionSummary): Promise<void> {
    setBusy(true);
    setActionError(null);
    try {
      const d = await client.getVersion(workflowId, v.versionId);
      setDetail({ kind: 'view', version: v, graph: d.graph });
    } catch (err) {
      setActionError(messageOf(err, 'Could not open that version.'));
    } finally {
      setBusy(false);
    }
  }

  /** First click picks the base; the second diffs it against the clicked version, older to newer. */
  async function handleCompare(v: VersionSummary): Promise<void> {
    if (!compareFrom) {
      setCompareFrom(v);
      setDetail(null);
      return;
    }
    if (compareFrom.versionId === v.versionId) {
      setCompareFrom(null);
      return;
    }
    const [older, newer] = compareFrom.versionNumber < v.versionNumber ? [compareFrom, v] : [v, compareFrom];
    setBusy(true);
    setActionError(null);
    try {
      const [a, b] = await Promise.all([client.getVersion(workflowId, older.versionId), client.getVersion(workflowId, newer.versionId)]);
      setDetail({ kind: 'compare', older, newer, diff: diffGraphs(a.graph, b.graph) });
      setCompareFrom(null);
    } catch (err) {
      setActionError(messageOf(err, 'Could not compare those versions.'));
    } finally {
      setBusy(false);
    }
  }

  /** Saves that version's graph as a new draft version and loads it into the editor. */
  async function handleRestore(v: VersionSummary): Promise<void> {
    setBusy(true);
    setActionError(null);
    try {
      const restored = await client.restoreVersion(workflowId, v.versionId);
      setConfirmRestoreId(null);
      setDetail(null);
      onRestored(restored);
    } catch (err) {
      setActionError(messageOf(err, 'Could not restore that version.'));
    } finally {
      setBusy(false);
    }
  }

  if (error) {
    return (
      <p role="alert" className="text-xs text-danger">
        {error}
      </p>
    );
  }
  if (!versions) {
    return <p className="text-xs text-ink-soft">Loading versions…</p>;
  }
  if (versions.length === 0) {
    return <p className="text-xs text-ink-muted">No versions yet. Save a version and it will appear here.</p>;
  }

  return (
    <div className="flex gap-4">
      <div className="min-w-0 flex-1">
        {compareFrom && (
          <p className="mb-2 rounded-sm bg-accent-tint px-2 py-1 text-xs text-ink" role="status">
            Comparing from v{compareFrom.versionNumber}: pick another version to compare it with.
          </p>
        )}
        {actionError && (
          <p role="alert" className="mb-2 text-xs text-danger">
            {actionError}
          </p>
        )}
        <ul className="space-y-1.5" aria-label="Versions">
          {versions.map((v) => (
            <li key={v.versionId} className="rounded-sm border border-line bg-surface p-2 text-xs" data-testid={`version-row-${v.versionNumber}`}>
              <div className="flex flex-wrap items-center gap-x-2 gap-y-0.5">
                <span className="font-semibold text-ink">v{v.versionNumber}</span>
                <span className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-ink-soft">{v.status}</span>
                {v.isHead && <span className="rounded-sm bg-accent-tint px-1.5 py-0.5 text-ink">Latest</span>}
                {v.environments.map((e) => (
                  <span key={e} className="rounded-sm bg-success-tint px-1.5 py-0.5 text-success">
                    Live in {e}
                  </span>
                ))}
                <span className="text-ink-soft">
                  {authorLabel(v.authorDisplayName, v.authorId)} - {formatWhen(v.createdAtUtc)}
                </span>
              </div>
              <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
                <button type="button" disabled={busy} onClick={() => void handleView(v)} className="btn-secondary px-2 py-0.5 text-xs disabled:opacity-50">
                  View
                </button>
                <button type="button" disabled={busy} onClick={() => void handleCompare(v)} className="btn-secondary px-2 py-0.5 text-xs disabled:opacity-50">
                  {!compareFrom ? 'Compare' : compareFrom.versionId === v.versionId ? 'Cancel compare' : `Compare with v${compareFrom.versionNumber}`}
                </button>
                {!canAuthor ? null : confirmRestoreId === v.versionId ? (
                  <>
                    <span className="text-ink-soft">
                      Save v{v.versionNumber} as a new version and load it?{hasUnsavedChanges ? ' Unsaved edits in the editor will be replaced.' : ''}
                    </span>
                    <button type="button" disabled={busy} onClick={() => void handleRestore(v)} className="btn-primary px-2 py-0.5 text-xs disabled:opacity-50">
                      Confirm restore
                    </button>
                    <button type="button" disabled={busy} onClick={() => setConfirmRestoreId(null)} className="btn-secondary px-2 py-0.5 text-xs">
                      Cancel
                    </button>
                  </>
                ) : (
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => setConfirmRestoreId(v.versionId)}
                    title="Saves this version's graph as a new draft version; the old version is not modified."
                    className="btn-secondary px-2 py-0.5 text-xs disabled:opacity-50"
                  >
                    Restore
                  </button>
                )}
                {canPromote && (
                  <button type="button" disabled={busy} onClick={() => onPromote(v.versionId)} className="btn-secondary px-2 py-0.5 text-xs disabled:opacity-50">
                    Promote…
                  </button>
                )}
              </div>
            </li>
          ))}
        </ul>
      </div>

      {detail && (
        <div className="min-w-0 flex-1 rounded-sm border border-line bg-surface-2 p-3">
          <div className="mb-2 flex items-center justify-between">
            <h3 className="text-sm font-semibold text-ink">
              {detail.kind === 'view' ? `v${detail.version.versionNumber} (read-only)` : `Compare v${detail.older.versionNumber} and v${detail.newer.versionNumber}`}
            </h3>
            <button type="button" onClick={() => setDetail(null)} className="text-xs text-ink-soft underline">
              Close
            </button>
          </div>
          {detail.kind === 'view' ? (
            <ReadOnlyGraphView graph={detail.graph} />
          ) : (
            <GraphDiffView diff={detail.diff} olderLabel={`v${detail.older.versionNumber}`} newerLabel={`v${detail.newer.versionNumber}`} />
          )}
        </div>
      )}
    </div>
  );
}
