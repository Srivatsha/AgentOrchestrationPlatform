// File: useWorkflowAutosave.ts
// The debounced background save, extracted from WorkflowStudioPage because the bugs it has had were
// all timing bugs that nothing could test from inside a 900-line page. Three rules it now guarantees:
//
// 1. It never saves without a trustworthy baseline. A null baseline means the real draft was never
//    seen, usually because loading failed and the canvas is showing an empty placeholder. Saving then
//    would overwrite the real workflow with that placeholder, with no conflict check, because the
//    concurrency base is null too.
// 2. A save that finishes after the author moved to another workflow touches nothing. Otherwise its
//    version id and content land in the new workflow's baseline and cause a false conflict.
// 3. An edit made while a save is in flight is not forgotten. It re-runs when that save finishes, so
//    "Saved" can't sit there while the newest edit is unsaved.
//
// The refs are the page's, because explicit Save, conflict resolution and loading share them.

import { useCallback, useEffect, useRef, useState, type MutableRefObject } from 'react';
import type { PublishResult } from '../api/publishClient';
import type { AutosaveStatus } from '../components/Toolbar/StudioToolbar';
import type { WorkflowGraph } from '../domain/types';

export type { AutosaveStatus };

/** Inputs to {@link useWorkflowAutosave}. */
export interface WorkflowAutosaveOptions {
  readonly workflowId: string;
  readonly graph: WorkflowGraph;
  /** True while the draft is loading or a conflict awaits the author's choice. */
  readonly paused: boolean;
  /** True when the Registry would refuse this graph's shape outright, so saving is pointless. */
  readonly structurallyBlocked: boolean;
  readonly debounceMs: number;
  /** The content last known saved, or null if the real draft was never seen. */
  readonly lastSavedGraphJsonRef: MutableRefObject<string | null>;
  /** The optimistic-concurrency base for the next save. */
  readonly baseVersionIdRef: MutableRefObject<string | null>;
  /** True while any save is in flight, so an explicit save and this one never race. */
  readonly isSavingRef: MutableRefObject<boolean>;
  /** Bumped by the page each time a different workflow opens; identifies which one a save belongs to. */
  readonly generationRef: MutableRefObject<number>;
  readonly save: (workflowId: string, graph: WorkflowGraph, baseVersionId: string | null) => Promise<PublishResult>;
  readonly onStatus: (status: AutosaveStatus) => void;
  readonly onSaved?: (versionId: string) => void;
  readonly onConflict: (message: string) => void;
}

/**
 * Saves the graph after a pause in editing.
 *
 * Steps, on each graph change:
 * 1. Stop if there is no workflow, it is paused, or there is no trustworthy baseline (rule 1).
 * 2. Stop if nothing changed from the baseline, or the Registry would refuse this shape.
 * 3. After the debounce, stop and remember to re-run if another save is in flight (rule 3).
 * 4. Save, then ignore the outcome if the author has moved on (rule 2).
 * 5. Re-run if a later edit's debounce fired while this save was in flight.
 *
 * @returns A function an explicit save calls when it finishes, so an edit it held up gets saved.
 */
export function useWorkflowAutosave(options: WorkflowAutosaveOptions): () => void {
  const { workflowId, graph, paused, structurallyBlocked, debounceMs } = options;
  const [rerunTick, setRerunTick] = useState(0);
  const rerunRequestedRef = useRef(false);
  const latestRef = useRef(options);
  latestRef.current = options;

  const rerunIfRequested = useCallback(() => {
    if (rerunRequestedRef.current) {
      rerunRequestedRef.current = false;
      setRerunTick((tick) => tick + 1);
    }
  }, []);

  useEffect(() => {
    const opts = latestRef.current;
    const id = workflowId.trim();
    if (!id || paused || opts.lastSavedGraphJsonRef.current === null) return;

    const attemptedJson = JSON.stringify(graph);
    if (attemptedJson === opts.lastSavedGraphJsonRef.current) return;

    if (structurallyBlocked) {
      // Clears itself on the next graph change, since this effect re-runs on every one.
      opts.onStatus({ kind: 'blocked' });
      return;
    }

    opts.onStatus({ kind: 'pending' });
    const timer = window.setTimeout(() => {
      void (async () => {
        if (opts.isSavingRef.current) {
          rerunRequestedRef.current = true;
          return;
        }

        const generation = opts.generationRef.current;
        const stillCurrent = () => opts.generationRef.current === generation;
        opts.isSavingRef.current = true;
        opts.onStatus({ kind: 'saving' });
        try {
          const result = await opts.save(id, graph, opts.baseVersionIdRef.current);
          if (!stillCurrent()) return;
          if (result.kind === 'saved') {
            opts.lastSavedGraphJsonRef.current = attemptedJson;
            opts.baseVersionIdRef.current = result.workflowVersionId;
            opts.onSaved?.(result.workflowVersionId);
            opts.onStatus({ kind: 'saved' });
          } else if (result.kind === 'conflict') {
            opts.onStatus({ kind: 'conflict' });
            opts.onConflict(result.message);
          } else if (result.kind === 'workflow-not-found') {
            opts.onStatus({ kind: 'failed', message: 'Workflow not found for this tenant.' });
          } else {
            opts.onStatus({ kind: 'failed', message: result.error });
          }
        } catch (err) {
          if (stillCurrent()) opts.onStatus({ kind: 'failed', message: err instanceof Error ? err.message : 'Unknown error.' });
        } finally {
          opts.isSavingRef.current = false;
          // Only an edit that was held up re-runs, so a save that keeps failing doesn't loop. An edit
          // whose debounce hasn't fired yet needs nothing: its own timer will save it.
          rerunIfRequested();
        }
      })();
    }, debounceMs);

    return () => window.clearTimeout(timer);
  }, [graph, workflowId, paused, structurallyBlocked, debounceMs, rerunTick, rerunIfRequested]);

  return rerunIfRequested;
}
