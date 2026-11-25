/**
 * File: useBeforeRun.ts
 * Added 2026-11-25 (build-setup-getting-started). One small hook for the wizard's Test and Discover buttons: with a login picked, the
 * first click records the early submission (the draft becomes "still setting up", not ready for approval) and then runs the job, so
 * the user never goes back to a separate button. If the early submission fails, its error is kept for one line of text and the job
 * is not started. It holds no secret.
 */
import { useCallback, useState } from 'react';
import type { FrameworkFailure } from '../connectorDisplay';

/** What the hook returns. */
export interface BeforeRunState {
  /** The early-submit refusal, or null. */
  prepFailure: FrameworkFailure | null;
  /** True while the early submission is in flight. */
  preparing: boolean;
  /** Runs the early submission (when given) and, only if it succeeded, the action. */
  run(action: () => void | Promise<void>): Promise<void>;
}

/**
 * Wraps a job start with the early submission.
 * @param beforeRun The wizard's ensure-submitted call (null result means ready), or undefined when no early submission applies.
 * @returns The refusal, the busy flag and the run function.
 * @remarks Steps: clear the old refusal; call beforeRun; when it returns a failure keep it and stop; otherwise run the action.
 */
export function useBeforeRun(beforeRun?: () => Promise<FrameworkFailure | null>): BeforeRunState {
  const [prepFailure, setPrepFailure] = useState<FrameworkFailure | null>(null);
  const [preparing, setPreparing] = useState(false);
  const run = useCallback(
    async (action: () => void | Promise<void>) => {
      setPrepFailure(null);
      if (beforeRun) {
        setPreparing(true);
        const failure = await beforeRun();
        setPreparing(false);
        if (failure) {
          setPrepFailure(failure);
          return;
        }
      }
      await action();
    },
    [beforeRun],
  );
  return { prepFailure, preparing, run };
}
