// File: useTestRun.ts
// The Studio "Test run" action as a hook, so it can be tested without rendering the whole page.
import { useCallback, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { ApiError } from '@/shared/api/errors';
import type { IWorkflowRunControlClient } from '../api/runsClient';
import type { TestRunUiState } from '../components/Toolbar/StudioToolbar';

/** What {@link useTestRun} hands the page. */
export interface UseTestRunResult {
  /** idle, starting, or failed with the message the toolbar shows. */
  readonly state: TestRunUiState;
  /** Starts the test run for the open workflow with the given input JSON (default an empty object); a no-op when no workflow is open. */
  readonly start: (inputJson?: string) => Promise<void>;
  /** Clears a previous failure (used when the open workflow changes). */
  readonly reset: () => void;
}

/**
 * Words a failed start for the toolbar. The Gateway answers 404 both when the workflow has no
 * version promoted to its environment and when the workflow does not exist (its run service
 * collapses both into one "has no version promoted to environment" problem), so the two cannot be
 * told apart from the response. The Gateway's own title is shown as-is, followed by what to do.
 * @param err Whatever the runs client threw.
 * @returns The message to show.
 */
export function describeTestRunFailure(err: unknown): string {
  if (err instanceof ApiError && err.status === 404) {
    return `${err.message} Use Promote... to put a version live first.`;
  }
  return err instanceof Error ? err.message : 'Unknown error.';
}

/**
 * Test run: starts a run of the workflow's PROMOTED version (never the draft on the canvas) with the
 * given input JSON (an empty object by default) and lands on it in Runs, where the live timeline, cancel and run-again live.
 * @param workflowId The open workflow's id (blank when none is open).
 * @param runsClient The shared runs client.
 * @returns The action's state and its start/reset functions.
 * @remarks
 * Steps on start:
 * 1. Require an open workflow.
 * 2. Start the run through the client with the given input.
 * 3. On success navigate to /runs/:runId, remembering this Studio URL as the Back target.
 * 4. On failure keep the user in Studio and expose why (see {@link describeTestRunFailure}).
 */
export function useTestRun(workflowId: string, runsClient: IWorkflowRunControlClient): UseTestRunResult {
  const navigate = useNavigate();
  const [state, setState] = useState<TestRunUiState>({ kind: 'idle' });

  const start = useCallback(async (inputJson: string = '{}'): Promise<void> => {
    const id = workflowId.trim();
    if (!id) return;
    setState({ kind: 'starting' });
    try {
      const { runId } = await runsClient.startRun(id, inputJson);
      setState({ kind: 'idle' });
      navigate(`/runs/${encodeURIComponent(runId)}`, { state: { from: `/workflow-studio?workflowId=${encodeURIComponent(id)}` } });
    } catch (err) {
      setState({ kind: 'failed', message: describeTestRunFailure(err) });
    }
  }, [workflowId, runsClient, navigate]);

  const reset = useCallback(() => setState({ kind: 'idle' }), []);

  return { state, start, reset };
}
