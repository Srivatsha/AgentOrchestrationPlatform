/**
 * File: StartRunDialog.tsx
 * "Start a run" from the Execution console: pick a workflow by name, see exactly which version will
 * run, give it JSON input, and start it. Like Studio's Run button this ALWAYS runs the version
 * promoted to the Gateway's environment, never a draft, and says so before the person confirms;
 * with nothing promoted it explains why instead of starting something they did not choose.
 * It reads workflows and the promotion state, and writes through `IWorkflowRunControlClient` only.
 */
import { useEffect, useState } from 'react';
import { Dialog } from '@/shared/ui/Dialog';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { workflowOptionLabel } from '@/shared/ui/WorkflowNameWithProject';
import { useWorkflowOptions } from './hooks/useWorkflowOptions';
import { RUN_ENVIRONMENT, parseRunInput, resolveRunTarget, type RunTarget } from '@/features/studio/domain/runs/runView';

/** Props for {@link StartRunDialog}. */
export interface StartRunDialogProps {
  /** Offer only this project's workflows (a project's Runs tab), or null for all. */
  projectId: string | null;
  onClose(): void;
  /** Called with the new run's id once the Gateway accepted the start. */
  onStarted(runId: string): void;
}

/** What the person sees when starting is refused, in plain words. */
function startErrorText(err: unknown): string {
  if (err instanceof ApiError) {
    if (err.status === 403) return 'You do not have permission to start runs.';
    if (err.status === 429) return err.message || 'Too many runs are active. Try again shortly.';
    return err.message;
  }
  return 'Could not start the run.';
}

/**
 * The Start-a-run dialog.
 * @param props See {@link StartRunDialogProps}.
 * @returns The dialog element.
 * @remarks
 * Steps:
 * 1. List workflows (loading, empty and error states shown).
 * 2. On choosing one, read its promotion state and resolve which version would run.
 * 3. Validate the input as JSON before sending anything.
 * 4. Start through the control client; on success hand the run id to `onStarted`.
 */
export function StartRunDialog({ projectId, onClose, onStarted }: StartRunDialogProps) {
  const { runControlClient, versionsClient } = useClients();
  const { workflows, isLoading, error } = useWorkflowOptions(projectId);
  const [workflowId, setWorkflowId] = useState('');
  const [target, setTarget] = useState<RunTarget | null>(null);
  const [targetError, setTargetError] = useState<string | null>(null);
  const [inputText, setInputText] = useState('{\n  \n}');
  const [inputError, setInputError] = useState<string | null>(null);
  const [startError, setStartError] = useState<string | null>(null);
  const [starting, setStarting] = useState(false);

  useEffect(() => {
    setTarget(null);
    setTargetError(null);
    if (!workflowId) return;
    let cancelled = false;
    versionsClient
      .getPromotionOverview(workflowId)
      .then((overview) => {
        if (!cancelled) setTarget(resolveRunTarget(overview));
      })
      .catch((err: unknown) => {
        if (!cancelled) setTargetError(err instanceof Error ? err.message : 'Could not read which version is promoted.');
      });
    return () => {
      cancelled = true;
    };
  }, [versionsClient, workflowId]);

  /** Validates the input then starts the run. */
  async function handleStart(): Promise<void> {
    const parsed = parseRunInput(inputText);
    if (!parsed.ok) {
      setInputError(parsed.error);
      return;
    }
    setInputError(null);
    setStartError(null);
    setStarting(true);
    try {
      const { runId } = await runControlClient.startRun(workflowId, parsed.json);
      onStarted(runId);
    } catch (err) {
      setStartError(startErrorText(err));
      setStarting(false);
    }
  }

  const canStart = Boolean(workflowId) && target?.canRun === true && !starting;

  return (
    <Dialog title="Start a run" onClose={onClose}>
      <div className="flex flex-col gap-3">
        {isLoading ? (
          <p className="text-sm text-ink-soft">Loading workflows…</p>
        ) : error ? (
          <p className="text-sm text-danger" role="alert">
            {error.status === 403 ? 'You do not have permission to see workflows.' : error.message}
          </p>
        ) : workflows.length === 0 ? (
          <p className="text-sm text-ink-soft" role="status">
            There are no workflows to run{projectId ? ' in this project' : ''} yet. Create one in Workflow Studio first.
          </p>
        ) : (
          <div>
            <label className="field-label" htmlFor="start-run-workflow">
              Workflow
            </label>
            <select id="start-run-workflow" className="field-input" value={workflowId} onChange={(e) => setWorkflowId(e.target.value)}>
              <option value="">Choose a workflow…</option>
              {workflows.map((w) => (
                <option key={w.workflowId} value={w.workflowId}>
                  {workflowOptionLabel(w.name, w.projectName)}
                </option>
              ))}
            </select>
          </div>
        )}

        {workflowId && targetError && (
          <p className="text-sm text-danger" role="alert">
            {targetError}
          </p>
        )}
        {workflowId && target && target.canRun && (
          <p className="text-sm text-ink" data-testid="start-run-target">
            Will run <span className="font-semibold">version {target.versionNumber}</span>, the version promoted to {RUN_ENVIRONMENT}. A draft is never run.
          </p>
        )}
        {workflowId && target && !target.canRun && (
          <p className="text-sm text-ink" role="status" data-testid="start-run-not-promoted">
            {target.reason}
          </p>
        )}

        <div>
          <label className="field-label" htmlFor="start-run-input">
            Run input (JSON)
          </label>
          <textarea
            id="start-run-input"
            className="field-input font-mono text-xs"
            rows={5}
            spellCheck={false}
            value={inputText}
            onChange={(e) => {
              setInputText(e.target.value);
              setInputError(null);
            }}
          />
          {inputError && (
            <p className="mt-1 text-xs text-danger" role="alert">
              {inputError}
            </p>
          )}
        </div>

        {startError && (
          <p className="text-sm text-danger" role="alert" data-testid="start-run-error">
            {startError}
          </p>
        )}

        <div className="flex justify-end gap-2">
          <button type="button" className="btn-secondary" onClick={onClose}>
            Close
          </button>
          <button type="button" className="btn-primary" disabled={!canStart} onClick={() => void handleStart()}>
            {starting ? 'Starting…' : 'Start run'}
          </button>
        </div>
      </div>
    </Dialog>
  );
}
