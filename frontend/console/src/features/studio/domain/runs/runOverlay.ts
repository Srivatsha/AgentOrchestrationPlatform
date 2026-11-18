// File: runOverlay.ts
// Pure logic behind the run visualizer's status overlay: given the graph of the version a run
// executed, the run's timeline and the run's status, decide how every node is drawn and which edges
// were taken. No React and no clock, so it is unit-tested directly. Nothing is invented: a node the
// engine recorded no step for is "not reached" (or, for a timer wait, the wait it is asleep on), never
// guessed to be done. Vocabulary follows platform-flow-atlas.html section 03, and the run-level
// statuses (Paused, Retrying, Cancelled) are the same eight the run list uses.

import type { WorkflowGraph } from '../types';
import { WAIT_TIMER_TYPE_ID } from '../nodeTypes/waitTimerNodeType';
import { latestStepByNode, type RunNodeStepDto, type RunTimelineDto } from './runView';

/** How one node is drawn on the read-only run canvas. Eight states, each with its own icon and pattern as well as colour. */
export type RunNodeOverlay =
  | 'done'
  | 'running'
  | 'failed'
  | 'waiting-approval'
  | 'waiting-timer'
  | 'retrying'
  | 'cancelled'
  | 'not-reached';

/** Every overlay state in legend order. */
export const RUN_OVERLAY_ORDER: readonly RunNodeOverlay[] = [
  'done',
  'running',
  'waiting-approval',
  'waiting-timer',
  'retrying',
  'failed',
  'cancelled',
  'not-reached',
];

/** Short human text for an overlay state (legend, tooltip, aria label). */
export const RUN_OVERLAY_LABEL: Record<RunNodeOverlay, string> = {
  done: 'Done',
  running: 'Running',
  failed: 'Failed',
  'waiting-approval': 'Waiting for approval',
  'waiting-timer': 'Waiting (timer or event)',
  retrying: 'Retrying',
  cancelled: 'Cancelled',
  'not-reached': 'Not reached',
};

/** What a viewer should understand from each state, shown beside the legend entry. */
export const RUN_OVERLAY_HINT: Record<RunNodeOverlay, string> = {
  done: 'The step finished and the run moved on.',
  running: 'The step is executing now.',
  failed: 'The step failed.',
  'waiting-approval': 'Paused until a person approves or rejects.',
  'waiting-timer': 'Sleeping on a timer, or waiting for an event.',
  retrying: 'The last attempt failed and another is scheduled.',
  cancelled: 'The run was cancelled while this step was open.',
  'not-reached': 'The run never got here (yet).',
};

/** The computed picture of one run on its graph. */
export interface RunOverlay {
  /** Overlay state per node id; every graph node has an entry. */
  readonly nodes: ReadonlyMap<string, RunNodeOverlay>;
  /** Edges the run actually travelled. */
  readonly takenEdgeIds: ReadonlySet<string>;
}

/** Maps one step's server state to an overlay state. */
function stepOverlay(step: RunNodeStepDto): RunNodeOverlay {
  switch (step.state) {
    case 'Succeeded':
      return 'done';
    case 'Failed':
      return 'failed';
    case 'Running':
      return 'running';
    case 'WaitingOnApproval':
      return 'waiting-approval';
    default:
      return 'waiting-timer';
  }
}

/** The step that started last across the whole run, or null when there are none. */
function lastStartedStep(steps: readonly RunNodeStepDto[]): RunNodeStepDto | null {
  let last: RunNodeStepDto | null = null;
  for (const s of steps) if (!last || Date.parse(s.startedAt) >= Date.parse(last.startedAt)) last = s;
  return last;
}

/**
 * Works out how every node and edge of `graph` is drawn for `timeline`.
 * @param graph The graph of the exact version the run executed.
 * @param timeline The run's timeline, or null before it has loaded.
 * @param runStatus The run's reconciled status (Queued, Running, Paused, Retrying, Completed, Failed, Cancelled).
 * @returns Overlay state for every node, and the set of taken edges.
 * @remarks
 * Steps:
 * 1. Take the latest visit of each node and map its state: Succeeded to done, Failed to failed,
 *    Running to running, WaitingOnApproval to waiting-approval, any other wait to waiting-timer.
 * 2. A run that ended Cancelled turns every step that was still open (running or waiting) into cancelled.
 * 3. A run in Retrying shows its most recently started step, if that step failed, as retrying.
 * 4. A node with no step is not reached, except that while the run sleeps on a timer the unvisited
 *    wait nodes directly after the last finished step show as waiting-timer (waits leave no step of their own).
 * 5. An edge counts as taken when both ends were visited and the target started at or after the source
 *    started. This covers loops (a later visit of the loop head after the loop tail) and leaves the
 *    untaken branch of a decision untouched.
 */
export function deriveRunOverlay(graph: WorkflowGraph, timeline: RunTimelineDto | null, runStatus: string): RunOverlay {
  const steps = timeline?.nodes ?? [];
  const latest = latestStepByNode(steps);
  const cancelled = runStatus === 'Cancelled';
  const retrying = runStatus === 'Retrying';
  const lastStep = lastStartedStep(steps);
  const nodes = new Map<string, RunNodeOverlay>();

  for (const node of graph.nodes) {
    const step = latest.get(node.nodeId);
    if (!step) {
      nodes.set(node.nodeId, 'not-reached');
      continue;
    }
    let state = stepOverlay(step);
    if (cancelled && (state === 'running' || state === 'waiting-approval' || state === 'waiting-timer')) state = 'cancelled';
    if (retrying && state === 'failed' && lastStep === step) state = 'retrying';
    nodes.set(node.nodeId, state);
  }

  const timerSleeping = Boolean(timeline?.waitingUntilUtc) && !timeline?.isTerminal;
  if (timerSleeping) {
    const finished = new Set(steps.filter((s) => s.state === 'Succeeded').map((s) => s.nodeId));
    for (const edge of graph.edges) {
      const target = graph.nodes.find((n) => n.nodeId === edge.toNodeId);
      if (target?.nodeType === WAIT_TIMER_TYPE_ID && !latest.has(target.nodeId) && finished.has(edge.fromNodeId)) {
        nodes.set(target.nodeId, 'waiting-timer');
      }
    }
  }

  const taken = new Set<string>();
  for (const edge of graph.edges) {
    const fromStarts = steps.filter((s) => s.nodeId === edge.fromNodeId).map((s) => Date.parse(s.startedAt));
    const toStarts = steps.filter((s) => s.nodeId === edge.toNodeId).map((s) => Date.parse(s.startedAt));
    if (fromStarts.length > 0 && toStarts.length > 0 && Math.max(...toStarts) >= Math.min(...fromStarts)) taken.add(edge.edgeId);
    else if (nodes.get(edge.toNodeId) === 'waiting-timer' && finished(nodes, edge.fromNodeId)) taken.add(edge.edgeId);
  }

  return { nodes, takenEdgeIds: taken };
}

/** True when a node drew as done, used to mark the edge into a timer wait as taken. */
function finished(nodes: ReadonlyMap<string, RunNodeOverlay>, nodeId: string): boolean {
  return nodes.get(nodeId) === 'done';
}
