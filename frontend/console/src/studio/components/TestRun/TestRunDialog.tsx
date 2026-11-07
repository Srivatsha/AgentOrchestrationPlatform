// File: TestRunDialog.tsx
// The dialog Studio's Test run opens. Test run always runs the version PROMOTED to Dev, never the
// canvas draft, so before offering to run this dialog reads which version is live in Dev and tells
// the author the truth: nothing is promoted (offer the release page's Promotions tab), or the canvas
// has edits that are not in the promoted version (offer "Promote..." or "Run the promoted version
// anyway"). It also holds a JSON input box, validated before sending, pre-filled with the last input
// used for this workflow in the session; plain Enter on the Run button runs it, Ctrl+Enter runs from
// inside the input box.

import { useEffect, useRef, useState } from 'react';
import { Dialog } from '../../../components/Dialog';
import type { IVersionsClient } from '../../api/versionsClient';
import type { WorkflowGraph } from '../../domain/types';
import { checkRunInput, getLastRunInput, setLastRunInput } from '../../state/testRunInput';

/** The environment Test run targets (the Gateway's default). */
const TEST_ENVIRONMENT = 'Dev';

/** What the dialog learned about the promoted version. */
type PromotedCheck =
  | { readonly kind: 'checking' }
  | { readonly kind: 'none' }
  | { readonly kind: 'same'; readonly versionNumber: number }
  | { readonly kind: 'differs'; readonly versionNumber: number }
  /** The check itself failed; running is still allowed, just without the comparison. */
  | { readonly kind: 'unknown'; readonly message: string };

/** Props for the dialog. */
export interface TestRunDialogProps {
  readonly workflowId: string;
  /** The graph currently on the canvas, compared with the promoted version's graph. */
  readonly canvasGraph: WorkflowGraph;
  readonly versionsClient: Pick<IVersionsClient, 'getPromotionOverview' | 'getVersion'>;
  /** Starts the run with the validated input JSON. */
  readonly onRun: (inputJson: string) => void;
  /** Opens the release page's Promotions tab. */
  readonly onPromote: () => void;
  readonly onClose: () => void;
}

/**
 * Renders the Test run dialog.
 *
 * Steps:
 * 1. On open, read the promotion overview and find the Dev environment.
 * 2. No live version: show the nothing-promoted message with an "Open release page" button.
 * 3. Otherwise read that version's graph and compare it with the canvas (JSON of both graphs, which
 *    were produced by the same mapper). Different means the unsaved-edits warning.
 * 4. Run validates the input first; invalid JSON shows an inline error and sends nothing. A valid
 *    input is remembered for this workflow, then handed to onRun.
 */
export function TestRunDialog({ workflowId, canvasGraph, versionsClient, onRun, onPromote, onClose }: TestRunDialogProps) {
  const [check, setCheck] = useState<PromotedCheck>({ kind: 'checking' });
  const [text, setText] = useState(() => getLastRunInput(workflowId));
  const [error, setError] = useState<string | null>(null);
  const runButtonRef = useRef<HTMLButtonElement>(null);
  // The canvas as it was when the dialog opened; the dialog is modal, so it cannot change underneath.
  const canvasJsonRef = useRef(JSON.stringify(canvasGraph));

  useEffect(() => {
    let cancelled = false;
    /** Reads which version is live in Dev and whether the canvas matches it. */
    async function load(): Promise<void> {
      try {
        const overview = await versionsClient.getPromotionOverview(workflowId);
        const dev = overview.environments.find((e) => e.environment.toLowerCase() === TEST_ENVIRONMENT.toLowerCase());
        if (!dev || !dev.versionId) {
          if (!cancelled) setCheck({ kind: 'none' });
          return;
        }
        const detail = await versionsClient.getVersion(workflowId, dev.versionId);
        const same = JSON.stringify(detail.graph) === canvasJsonRef.current;
        const versionNumber = dev.versionNumber ?? detail.version.versionNumber;
        if (!cancelled) setCheck({ kind: same ? 'same' : 'differs', versionNumber });
      } catch (err) {
        if (!cancelled) setCheck({ kind: 'unknown', message: err instanceof Error ? err.message : 'Unknown error.' });
      }
    }
    void load();
    return () => {
      cancelled = true;
    };
  }, [workflowId, versionsClient]);

  // Once the check settles into a runnable state, put focus on Run so plain Enter runs the last input.
  useEffect(() => {
    if (check.kind === 'same' || check.kind === 'differs' || check.kind === 'unknown') runButtonRef.current?.focus();
  }, [check.kind]);

  /** Validates the input, remembers it, and starts the run. */
  function handleRun(): void {
    const result = checkRunInput(text);
    if (!result.ok) {
      setError(result.message);
      return;
    }
    setError(null);
    setLastRunInput(workflowId, text);
    onRun(result.json);
  }

  const differs = check.kind === 'differs';

  return (
    <Dialog title="Test run" onClose={onClose}>
      <div className="flex flex-col gap-3" data-testid="test-run-dialog">
        {check.kind === 'checking' && (
          <p className="text-sm text-ink-soft" role="status">
            Checking which version is live in Dev…
          </p>
        )}

        {check.kind === 'none' && (
          <>
            <p className="text-sm text-ink" role="alert" data-testid="test-run-nothing-promoted">
              Nothing is promoted to Dev yet. Test run runs the promoted version, so promote a version first.
            </p>
            <div className="flex justify-end gap-2 pt-1">
              <button type="button" className="btn-secondary" onClick={onClose}>
                Cancel
              </button>
              <button type="button" className="btn-primary" onClick={onPromote} data-testid="test-run-open-release">
                Open release page
              </button>
            </div>
          </>
        )}

        {(check.kind === 'same' || check.kind === 'differs' || check.kind === 'unknown') && (
          <>
            {check.kind === 'differs' && (
              <div className="rounded-sm border border-warning bg-surface-2 p-2 text-sm text-ink" role="alert" data-testid="test-run-unsaved-warning">
                Your canvas has edits that are not in the version promoted to Dev (v{check.versionNumber}). Test run runs v{check.versionNumber}, not what you see here.
                <div className="mt-2">
                  <button type="button" className="btn-secondary px-2 py-1 text-xs" onClick={onPromote} data-testid="test-run-promote">
                    Promote…
                  </button>
                </div>
              </div>
            )}
            {check.kind === 'unknown' && (
              <p className="text-sm text-warning" role="alert">
                Could not check the promoted version ({check.message}). You can still run.
              </p>
            )}
            {check.kind === 'same' && <p className="text-sm text-ink-soft">Runs the version promoted to Dev (v{check.versionNumber}).</p>}

            <label className="flex flex-col gap-1 text-sm text-ink">
              Input (JSON)
              <textarea
                value={text}
                onChange={(e) => {
                  setText(e.target.value);
                  setError(null);
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                    e.preventDefault();
                    handleRun();
                  }
                }}
                rows={6}
                spellCheck={false}
                aria-invalid={error !== null}
                aria-describedby={error ? 'test-run-input-error' : undefined}
                className="rounded-sm border border-line bg-surface p-2 font-mono text-xs text-ink"
                data-testid="test-run-input"
              />
            </label>
            {error && (
              <p id="test-run-input-error" className="text-sm text-danger" role="alert" data-testid="test-run-input-error">
                {error}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <button type="button" className="btn-secondary" onClick={onClose}>
                Cancel
              </button>
              <button ref={runButtonRef} type="button" className="btn-primary" onClick={handleRun} data-testid="test-run-confirm">
                {differs ? 'Run the promoted version anyway' : 'Run'}
              </button>
            </div>
          </>
        )}
      </div>
    </Dialog>
  );
}
