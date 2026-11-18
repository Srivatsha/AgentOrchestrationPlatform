/**
 * File: useRunGraph.ts
 * Loads what the run page's graph pane draws: the graph of the EXACT version a run executed (never the
 * draft, the head or the promoted one), and the workflow's saved canvas layout. The graph comes from the
 * Registry's version read (`IVersionsClient.getVersion`, permission workflows.view); the layout from
 * `IWorkflowLayoutClient`. A version's graph is immutable, so it is read once per version id and never polled.
 *
 * The saved layout is what Studio saved: the deterministic auto layout plus the positions an author dragged, in
 * the saved flow direction. It belongs to the workflow, not to a version, so it is applied the way Studio applies
 * it on open: dragged positions of nodes this version no longer has are dropped, and nodes with no saved position
 * keep their auto-layout place. A layout that cannot be read, or none saved, means plain auto layout.
 */
import { useEffect, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { WorkflowGraph } from '@/features/studio/domain/types';
import {
  computeLayout,
  mergeWithPositionOverrides,
  prunePositionOverrides,
  type LayoutDirection,
  type NodePosition,
} from '@/features/studio/components/Canvas/layout';

/** What the graph pane renders. */
export type RunGraphState =
  | { status: 'loading' }
  | { status: 'ready'; graph: WorkflowGraph; positions: ReadonlyMap<string, NodePosition>; direction: LayoutDirection; layoutSource: 'saved' | 'auto' }
  | { status: 'error'; error: ApiError };

/**
 * Reads the pinned version's graph and layout.
 * @param workflowId The run's workflow; `undefined` while the run itself is still loading (the hook stays loading), null when the run has none (error).
 * @param versionId The run's pinned workflow version id; `undefined` while loading, null when missing.
 * @returns Loading, ready (graph, positions, direction, layout source) or error (with the ApiError, so 403 and 404 read differently).
 * @remarks
 * Steps:
 * 1. Read the version by id from the Registry; any failure becomes the error state with its status.
 * 2. In parallel read the saved layout; a failure or a 404 means auto layout.
 * 3. Draw the auto layout in the saved direction, with the saved (pruned) positions laid over it.
 * 4. A late answer for a previous run is dropped.
 */
export function useRunGraph(workflowId: string | null | undefined, versionId: string | null | undefined): RunGraphState {
  const unknownYet = workflowId === undefined || versionId === undefined;
  const { versionsClient, workflowLayoutClient } = useClients();
  const [raw, setRaw] = useState<
    | { status: 'loading' }
    | { status: 'ready'; graph: WorkflowGraph; layout: { positions: ReadonlyMap<string, NodePosition>; direction: LayoutDirection } | null }
    | { status: 'error'; error: ApiError }
  >({ status: 'loading' });

  useEffect(() => {
    if (unknownYet) {
      setRaw({ status: 'loading' });
      return;
    }
    if (!workflowId || !versionId) {
      setRaw({ status: 'error', error: new ApiError('This run has no workflow version to draw.', null, 'not-found') });
      return;
    }
    let cancelled = false;
    setRaw({ status: 'loading' });
    const layoutRead = workflowLayoutClient.load(workflowId).catch(() => null);
    versionsClient
      .getVersion(workflowId, versionId)
      .then(async (detail) => {
        const layout = await layoutRead;
        if (!cancelled) setRaw({ status: 'ready', graph: detail.graph, layout });
      })
      .catch((err: unknown) => {
        if (!cancelled) setRaw({ status: 'error', error: err instanceof ApiError ? err : new ApiError('Could not load the workflow graph.', null, 'unknown') });
      });
    return () => {
      cancelled = true;
    };
  }, [versionsClient, workflowLayoutClient, workflowId, versionId, unknownYet]);

  return useMemo<RunGraphState>(() => {
    if (raw.status !== 'ready') return raw;
    const { graph, layout } = raw;
    if (layout) {
      const overrides = prunePositionOverrides(layout.positions, new Set(graph.nodes.map((n) => n.nodeId)));
      const positions = mergeWithPositionOverrides(computeLayout(graph, layout.direction), overrides);
      return { status: 'ready', graph, positions, direction: layout.direction, layoutSource: 'saved' };
    }
    return { status: 'ready', graph, positions: computeLayout(graph, 'horizontal'), direction: 'horizontal', layoutSource: 'auto' };
  }, [raw]);
}
