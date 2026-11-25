// File: gatewayInfo.ts
// What the canvas says about a parallel fork, a parallel join and a for-each, apart from how they are drawn:
// which node types fan out or fan in, the join's "waits for all N" text, and in the run view the join's
// "k of N finished" count (derived from the run states the overlay already holds; nothing new is fetched).
// Pure functions: no React.

import { FOR_EACH_TYPE_ID } from '../../domain/nodeTypes/forEachNodeType';
import { PARALLEL_FORK_TYPE_ID } from '../../domain/nodeTypes/parallelForkNodeType';
import { PARALLEL_JOIN_TYPE_ID } from '../../domain/nodeTypes/parallelJoinNodeType';
import type { RunNodeOverlay } from '../../domain/runs/runOverlay';
import type { WorkflowGraph } from '../../domain/types';

/** True for the two gateways drawn as a diamond with a plus: a parallel fork and a parallel join. */
export function isParallelGateway(typeId: string | undefined): boolean {
  return typeId === PARALLEL_FORK_TYPE_ID || typeId === PARALLEL_JOIN_TYPE_ID;
}

/**
 * Says whether an edge is part of a fan-out or a fan-in, so the canvas draws it on a shared trunk.
 *
 * Steps:
 * 1. An edge INTO a parallel join is a fan-in ('in').
 * 2. An edge out of a parallel fork or a for-each, other than its OnFailure (error) edge, is a fan-out ('out'): the fork's branches, the for-each body and its after-loop step.
 * 3. Anything else is not a fan.
 */
export function fanOf(sourceTypeId: string | undefined, targetTypeId: string | undefined, conditionType: string): 'out' | 'in' | undefined {
  if (targetTypeId === PARALLEL_JOIN_TYPE_ID) return 'in';
  if ((sourceTypeId === PARALLEL_FORK_TYPE_ID || sourceTypeId === FOR_EACH_TYPE_ID) && conditionType !== 'OnFailure') return 'out';
  return undefined;
}

/** What a join shows under its diamond. */
export interface JoinCaption {
  /** Always: "waits for all N". */
  readonly waits: string;
  /** Run view only: "k of N finished". */
  readonly progress?: string;
}

/**
 * Builds a join's captions.
 *
 * Steps:
 * 1. N is the number of edges that arrive at the join.
 * 2. With a run overlay, k is how many of those edges start at a node whose run state is `done`.
 * 3. Without an overlay (Studio), there is no progress text.
 */
export function joinCaption(graph: WorkflowGraph, joinNodeId: string, overlay: ReadonlyMap<string, RunNodeOverlay> | undefined): JoinCaption {
  const arriving = graph.edges.filter((e) => e.toNodeId === joinNodeId);
  const total = arriving.length;
  const waits = `waits for all ${total}`;
  if (!overlay) return { waits };
  const finished = arriving.filter((e) => overlay.get(e.fromNodeId) === 'done').length;
  return { waits, progress: `${finished} of ${total} finished` };
}
