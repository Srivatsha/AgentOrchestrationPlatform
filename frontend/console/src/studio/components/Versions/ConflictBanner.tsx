// File: ConflictBanner.tsx
// Shown when the Registry refused a save with HTTP 409 because someone else saved a newer version
// since this editor loaded. It never resolves anything on its own: the author must pick, either
// reload the latest (discarding their local edits) or deliberately save theirs as a new version on
// top. Autosave stays paused for as long as this is displayed (WorkflowStudioPage.tsx).

/** Props for {@link ConflictBanner}. */
export interface ConflictBannerProps {
  /** The Registry's explanation, e.g. "Workflow has a newer version (v4)...". */
  readonly message: string;
  /** True while either resolution is in flight, to prevent a double click. */
  readonly busy: boolean;
  /** Error from a failed resolution attempt, if any. */
  readonly resolveError: string | null;
  readonly onReloadLatest: () => void;
  readonly onSaveMine: () => void;
}

/** The explicit conflict-resolution choice. */
export function ConflictBanner({ message, busy, resolveError, onReloadLatest, onSaveMine }: ConflictBannerProps) {
  return (
    <div role="alert" data-testid="conflict-banner" className="border-b border-line bg-warning-tint px-3 py-2 text-sm text-ink">
      <p className="font-semibold">Someone else saved a newer version of this workflow.</p>
      <p className="mt-0.5 text-xs text-ink-soft">
        {message} Autosave is paused until you choose how to resolve this.
      </p>
      {resolveError && <p className="mt-1 text-xs text-danger">{resolveError}</p>}
      <div className="mt-2 flex flex-wrap gap-2">
        <button type="button" disabled={busy} onClick={onReloadLatest} className="btn-secondary px-2.5 py-1 text-xs disabled:opacity-50">
          Reload latest (discard my changes)
        </button>
        <button type="button" disabled={busy} onClick={onSaveMine} className="btn-secondary px-2.5 py-1 text-xs disabled:opacity-50">
          Save mine as a new version anyway
        </button>
      </div>
    </div>
  );
}
