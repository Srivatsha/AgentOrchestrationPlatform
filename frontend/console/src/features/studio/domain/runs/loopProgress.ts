// File: loopProgress.ts
// How far each For Each has got in a run, worked out from the run timeline the run page already polls (one entry per
// visit of a step; a loop revisits its body steps once per row). Nothing is invented and no API is added:
//   * rows begun   = the most visits any body step has had;
//   * rows done    = successful visits of the last body step (the one with the line back to the loop);
//   * rows failed  = failed visits of any body step;
//   * the TOTAL is only known once the loop is over (nothing in flight and the run has moved past the loop or ended);
//     before that the sentence says "Row 6, 5 done, 0 failed" without an "of m", because the timeline does not carry the
//     collection's size. (A later change could read it from the step before the loop; see the implementation log.)
// Per-step pills read "k of m done" with the same total, or "k done" while it is unknown.

import type { WorkflowGraph } from '../types';
import { deriveLoopMemberships, type LoopMembership } from '../loops/loopMembership';
import type { RunNodeStepDto, RunTimelineDto } from './runView';

/** The progress of one For Each. */
export interface LoopProgress {
  readonly loopNodeId: string;
  /** Rows finished successfully. */
  readonly done: number;
  /** Rows that had a failed step. */
  readonly failed: number;
  /** The row being worked on (1-based), or the last row when nothing is in flight. 0 before the first row starts. */
  readonly current: number;
  /** How many rows there were, once known; null while the loop is still going or its size cannot be told. */
  readonly total: number | null;
  /** "Row 6 of 8, 5 done, 0 failed" (without " of 8" while the total is unknown). */
  readonly text: string;
  /** Per body step: its pill "5 of 8 done" (or "5 done"). */
  readonly stepPills: ReadonlyMap<string, string>;
}

/** True when a step is still open (running or waiting). */
function isOpen(step: RunNodeStepDto): boolean {
  return step.state === 'Running' || step.state === 'Waiting' || step.state === 'WaitingOnApproval';
}

/**
 * Works out the progress of every For Each that the run has started.
 * @param graph The graph of the version the run executed.
 * @param timeline The run's timeline, or null before it loads.
 * @returns Progress by loop node id; a loop whose body has not been visited has no entry.
 * @remarks
 * Steps:
 * 1. For each loop, count the visits of every body step by state.
 * 2. Rows begun is the largest number of visits of any body step; none means the loop has not started and gets no entry.
 * 3. Rows done is the largest count of successful visits among the steps with the line back to the loop (or, with none, among all body steps the smallest such count). Rows failed is the number of failed body-step visits.
 * 4. The total is known when no body step is open, rows begun equals done plus failed, and either the run is finished or a step after the loop has started; then it is done plus failed.
 * 5. Current is rows begun; a row in flight is the one being counted. Build the sentence and the per-step pills from these numbers.
 */
export function deriveLoopProgress(graph: WorkflowGraph, timeline: RunTimelineDto | null): Map<string, LoopProgress> {
  const result = new Map<string, LoopProgress>();
  if (!timeline) return result;
  const steps = timeline.nodes;
  for (const m of deriveLoopMemberships(graph)) {
    const progress = progressOf(m, steps, timeline);
    if (progress) result.set(m.loopNodeId, progress);
  }
  return result;
}

/** Progress of one loop, or null when its body has not been entered. */
function progressOf(m: LoopMembership, steps: readonly RunNodeStepDto[], timeline: RunTimelineDto): LoopProgress | null {
  if (m.memberIds.length === 0) return null;
  const body = new Set(m.memberIds);
  const bodySteps = steps.filter((s) => body.has(s.nodeId));
  if (bodySteps.length === 0) return null;

  const visitsOf = (nodeId: string) => bodySteps.filter((s) => s.nodeId === nodeId);
  const begun = Math.max(...m.memberIds.map((id) => visitsOf(id).length));
  const succeeded = (id: string) => visitsOf(id).filter((s) => s.state === 'Succeeded').length;
  const done = m.loopBackSourceIds.length > 0 ? Math.max(...m.loopBackSourceIds.map(succeeded)) : Math.min(...m.memberIds.map(succeeded));
  const failed = bodySteps.filter((s) => s.state === 'Failed').length;
  const anyOpen = bodySteps.some(isOpen);

  const exitTargets = new Set(m.exitEdges.map((e) => e.toNodeId));
  const movedOn = steps.some((s) => exitTargets.has(s.nodeId));
  const total = !anyOpen && begun === done + failed && (timeline.isTerminal || movedOn) ? done + failed : null;

  const current = begun;
  const text = total !== null ? `Row ${Math.max(current, 1)} of ${total}, ${done} done, ${failed} failed` : `Row ${Math.max(current, 1)}, ${done} done, ${failed} failed`;
  const pills = new Map<string, string>();
  for (const id of m.memberIds) {
    const k = succeeded(id);
    pills.set(id, total !== null ? `${k} of ${total} done` : `${k} done`);
  }
  return { loopNodeId: m.loopNodeId, done, failed, current, total, text, stepPills: pills };
}
