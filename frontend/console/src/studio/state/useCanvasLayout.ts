// File: useCanvasLayout.ts
// Owns where every node is drawn: the deterministic auto layout (layout.ts) overlaid with the
// author's hand-placed positions, and the load/save of those positions per workflow.
//
// Moved out of GraphCanvas.tsx (which used to hold the override Map in local state) because three
// things beyond the canvas now need to read or write positions - keyboard nudge, paste/duplicate,
// and persistence - and they must all see one source of truth.
//
// Positions are NOT part of WorkflowGraph and NOT in the undo history, and that is deliberate:
// registry versions are immutable and content-hashed, so storing x/y in the versioned graph would
// mint a new version every time a box moved (see 0021_Studio_WorkflowLayoutsSchemaAndTable.sql).
// They persist separately in studio.WorkflowLayouts via workflowLayoutClient.ts. Consequence: Undo
// reverts graph edits, not box movement.
//
// Save cadence: any user-driven position change (drag, nudge, paste, tidy, direction flip) schedules
// ONE debounced PUT; a drag fires continuously, so the debounce naturally means "after the drag
// ends". A pending save is flushed when switching workflows or unmounting so the last move is not
// lost. Loading a saved layout never schedules a save (nothing changed).

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { WorkflowGraph } from '../domain/types';
import { HttpWorkflowLayoutClient, type IWorkflowLayoutClient, type WorkflowLayout } from '../api/workflowLayoutClient';
import { computeLayout, mergeWithPositionOverrides, prunePositionOverrides, type LayoutDirection, type NodePosition } from '../components/Canvas/layout';

/** Idle time after the last position change before the layout is saved. */
export const LAYOUT_SAVE_DEBOUNCE_MS = 800;

/** Where the persisted layout currently stands, for a small UI indicator. */
export type LayoutSaveStatus = 'idle' | 'saving' | 'saved' | 'error';

/** What applying a freshly loaded server layout to the live graph means. */
export interface LayoutLoadPlan {
  /** Overrides to install: the saved positions minus nodes the graph no longer has. */
  readonly overrides: ReadonlyMap<string, NodePosition>;
  /** The direction to switch to, or null when the canvas is already on the saved one. */
  readonly adoptDirection: LayoutDirection | null;
}

/**
 * Pure merge rule for a loaded layout: prune positions for nodes that no longer exist (deleted
 * since the layout was saved) and adopt the saved flow direction, because x/y authored under one
 * axis are meaningless under the other - reopening a workflow should look as it was left.
 */
export function planLayoutLoad(layout: WorkflowLayout, currentNodeIds: ReadonlySet<string>, currentDirection: LayoutDirection): LayoutLoadPlan {
  return {
    overrides: prunePositionOverrides(layout.positions, currentNodeIds),
    adoptDirection: layout.direction === currentDirection ? null : layout.direction,
  };
}

/** Inputs for {@link useCanvasLayout}. */
export interface UseCanvasLayoutOptions {
  readonly graph: WorkflowGraph;
  readonly direction: LayoutDirection;
  /** The open workflow ('' = unsaved session: positions work but are not persisted). */
  readonly workflowId: string;
  /** False while the workflow's graph is still loading - the saved layout is applied only once the graph it refers to is in place, else it would be pruned against the previous workflow's nodes. */
  readonly graphReady: boolean;
  /** Called when the saved layout was authored under a different flow direction. */
  readonly onAdoptDirection: (direction: LayoutDirection) => void;
  /** Injected for tests; defaults to the real HTTP client. */
  readonly client?: IWorkflowLayoutClient;
}

/** What {@link useCanvasLayout} exposes to the page/canvas. */
export interface CanvasLayout {
  /** Effective position of every node: auto layout overlaid with hand-placed positions. */
  readonly positions: ReadonlyMap<string, NodePosition>;
  /** True when at least one node has a hand-placed position (enables "Tidy layout"). */
  readonly hasOverrides: boolean;
  /** Writes hand-placed positions for the given nodes (drag, nudge, paste) and schedules a save. */
  readonly setNodePositions: (updates: ReadonlyMap<string, NodePosition>) => void;
  /** Clears every hand-placed position back to the auto layout and saves immediately. */
  readonly tidy: () => void;
  readonly saveStatus: LayoutSaveStatus;
}

const defaultClient: IWorkflowLayoutClient = new HttpWorkflowLayoutClient();

/**
 * Computes effective node positions and keeps them persisted.
 *
 * Steps:
 * 1. Positions = computeLayout(graph) merged with the override map (mergeWithPositionOverrides).
 * 2. On workflow change: flush any pending save for the previous workflow, clear overrides, fetch
 *    the new workflow's saved layout; apply it (planLayoutLoad) once `graphReady`.
 * 3. On direction change (not caused by adopting a saved direction): clear overrides and save, so
 *    the stored direction/positions pair stays coherent.
 * 4. Prune overrides when graph nodes disappear (delete, or undo of an add).
 * 5. Debounced save after any user position change.
 */
export function useCanvasLayout({ graph, direction, workflowId, graphReady, onAdoptDirection, client = defaultClient }: UseCanvasLayoutOptions): CanvasLayout {
  const [overrides, setOverrides] = useState<ReadonlyMap<string, NodePosition>>(new Map());
  const [saveStatus, setSaveStatus] = useState<LayoutSaveStatus>('idle');
  const [pendingServerLayout, setPendingServerLayout] = useState<{ workflowId: string; layout: WorkflowLayout } | null>(null);

  // Latest values for the debounced/flush callbacks, which must not close over stale renders.
  const overridesRef = useRef(overrides);
  overridesRef.current = overrides;
  const directionRef = useRef(direction);
  directionRef.current = direction;
  const workflowIdRef = useRef(workflowId);
  const saveTimerRef = useRef<number | null>(null);
  /** The workflow a pending save belongs to (it can differ from the current one mid-switch). */
  const pendingSaveForRef = useRef<string | null>(null);
  /** Set when a loaded layout flips the direction, so the direction-reset effect does not immediately wipe the just-loaded positions. */
  const adoptedDirectionRef = useRef<LayoutDirection | null>(null);
  /** True once the saved layout (or its absence) has been applied for the current workflow - saving before that would clobber it with empty overrides. */
  const layoutAppliedRef = useRef(false);

  const positions = useMemo(() => mergeWithPositionOverrides(computeLayout(graph, direction), overrides), [graph, direction, overrides]);

  const flushSave = useCallback(
    async (forWorkflowId: string) => {
      if (!forWorkflowId) return;
      setSaveStatus('saving');
      try {
        await client.save(forWorkflowId, { positions: overridesRef.current, direction: directionRef.current });
        setSaveStatus('saved');
      } catch {
        // Layout is a convenience, never worth interrupting authoring for; surface it via the status indicator only.
        setSaveStatus('error');
      }
    },
    [client],
  );

  const scheduleSave = useCallback(
    (immediate = false) => {
      const id = workflowIdRef.current;
      if (!id || !layoutAppliedRef.current) return;
      if (saveTimerRef.current !== null) window.clearTimeout(saveTimerRef.current);
      pendingSaveForRef.current = id;
      /** Saves the layout, once the debounce has passed. */
      const run = () => {
        saveTimerRef.current = null;
        pendingSaveForRef.current = null;
        void flushSave(id);
      };
      // "Immediate" still defers one tick, so the state update that triggered this save has been
      // committed and is reflected in overridesRef by the time the PUT body is built.
      saveTimerRef.current = window.setTimeout(run, immediate ? 0 : LAYOUT_SAVE_DEBOUNCE_MS);
    },
    [flushSave],
  );

  // Workflow switch / unmount: flush the previous workflow's pending save, then reset.
  useEffect(() => {
    workflowIdRef.current = workflowId;
    layoutAppliedRef.current = false;
    setOverrides(new Map());
    setPendingServerLayout(null);
    setSaveStatus('idle');

    let cancelled = false;
    if (workflowId) {
      client
        .load(workflowId)
        .then((layout) => {
          if (cancelled) return;
          if (layout) {
            setPendingServerLayout({ workflowId, layout });
          } else {
            // Never saved: nothing to apply, saving is allowed from now on.
            layoutAppliedRef.current = true;
          }
        })
        .catch(() => {
          if (cancelled) return;
          // Could not read the layout: fall back to the auto layout, but do NOT enable saving over a layout we failed to see.
          setSaveStatus('error');
        });
    }

    return () => {
      cancelled = true;
      if (saveTimerRef.current !== null) {
        window.clearTimeout(saveTimerRef.current);
        saveTimerRef.current = null;
        const pendingFor = pendingSaveForRef.current;
        pendingSaveForRef.current = null;
        if (pendingFor) {
          // Fire-and-forget with the values captured now (overridesRef still holds the old workflow's map at cleanup time).
          void client.save(pendingFor, { positions: overridesRef.current, direction: directionRef.current }).catch(() => undefined);
        }
      }
    };
  }, [workflowId, client]);

  // Apply the loaded layout only once the graph it describes is in place.
  useEffect(() => {
    if (!pendingServerLayout || !graphReady || pendingServerLayout.workflowId !== workflowId) return;
    const plan = planLayoutLoad(pendingServerLayout.layout, new Set(graph.nodes.map((n) => n.nodeId)), direction);
    if (plan.adoptDirection) {
      adoptedDirectionRef.current = plan.adoptDirection;
      onAdoptDirection(plan.adoptDirection);
    }
    setOverrides(plan.overrides);
    layoutAppliedRef.current = true;
    setPendingServerLayout(null);
  }, [pendingServerLayout, graphReady, workflowId, graph, direction, onAdoptDirection]);

  // Direction flip: x/y authored on the old axis are meaningless on the new one.
  const previousDirectionRef = useRef(direction);
  useEffect(() => {
    if (previousDirectionRef.current === direction) return;
    previousDirectionRef.current = direction;
    if (adoptedDirectionRef.current === direction) {
      adoptedDirectionRef.current = null;
      return;
    }
    setOverrides(new Map());
    scheduleSave();
  }, [direction, scheduleSave]);

  // Drop overrides for nodes that no longer exist (REMOVE_NODE, or UNDO past the ADD).
  useEffect(() => {
    const ids = new Set(graph.nodes.map((n) => n.nodeId));
    setOverrides((prev) => prunePositionOverrides(prev, ids));
  }, [graph]);

  const setNodePositions = useCallback(
    (updates: ReadonlyMap<string, NodePosition>) => {
      if (updates.size === 0) return;
      setOverrides((prev) => {
        const next = new Map(prev);
        for (const [id, p] of updates) next.set(id, p);
        return next;
      });
      scheduleSave();
    },
    [scheduleSave],
  );

  const tidy = useCallback(() => {
    setOverrides(new Map());
    scheduleSave(true);
  }, [scheduleSave]);

  return { positions, hasOverrides: overrides.size > 0, setNodePositions, tidy, saveStatus };
}
