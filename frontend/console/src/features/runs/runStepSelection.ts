/**
 * File: runStepSelection.ts
 * Pure helpers for the run page's linked selection. The selected step lives in the URL as `?step=`, so a
 * link opens the page with the same step highlighted. The value is a node id (meaning that node's latest
 * visit) or `nodeId#visit` (one specific visit of a node a loop ran more than once).
 */
import { latestStepByNode, type RunNodeStepDto } from '@/features/studio/domain/runs/runView';

/** The URL query parameter that holds the selected step. */
export const STEP_PARAM = 'step';

/** A step selection split into its parts. */
export interface StepSelection {
  nodeId: string;
  /** The visit asked for, or null for "the latest visit". */
  visit: number | null;
}

/**
 * Reads a `?step=` value.
 * @param value The raw parameter, or null when absent.
 * @returns The selection, or null when there is none.
 */
export function parseStepParam(value: string | null): StepSelection | null {
  if (!value) return null;
  const hash = value.lastIndexOf('#');
  if (hash > 0) {
    const visit = Number(value.slice(hash + 1));
    if (Number.isInteger(visit) && visit > 0) return { nodeId: value.slice(0, hash), visit };
  }
  return { nodeId: value, visit: null };
}

/**
 * Writes a step as its `?step=` value: a bare node id for its latest visit, `nodeId#visit` otherwise.
 * @param step The step to point at.
 * @param steps Every step of the run, to tell whether this is the node's latest visit.
 */
export function stepToParam(step: RunNodeStepDto, steps: readonly RunNodeStepDto[]): string {
  return latestStepByNode(steps).get(step.nodeId) === step ? step.nodeId : `${step.nodeId}#${step.visit}`;
}

/**
 * Finds the step a selection points at.
 * @param selection The parsed selection.
 * @param steps Every step of the run.
 * @returns The step, or null when the node has no recorded step (not reached, or the run has not got there).
 */
export function resolveSelectedStep(selection: StepSelection | null, steps: readonly RunNodeStepDto[]): RunNodeStepDto | null {
  if (!selection) return null;
  if (selection.visit !== null) return steps.find((s) => s.nodeId === selection.nodeId && s.visit === selection.visit) ?? null;
  return latestStepByNode(steps).get(selection.nodeId) ?? null;
}
