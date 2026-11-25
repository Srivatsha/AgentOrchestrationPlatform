/**
 * File: stepFormat.ts
 * Small pure helpers of the Steps tab: money and time text, the outcome chips of a step (derived from its state, its issues and
 * its tool calls) and the row key. No component code, so they are easy to test.
 */
import type { RunIssueDto, RunStepItemDto } from '@/shared/api/IRunStepsClient';

/** Tone of a chip; maps to design-token classes in `StepChip`. */
export type ChipTone = 'success' | 'danger' | 'warning' | 'neutral' | 'info';

/** One chip on a row. */
export interface StepChipSpec {
  label: string;
  tone: ChipTone;
}

/**
 * Formats a US dollar amount.
 * @param usd The amount.
 * @returns `$0.00` for zero, `<$0.01` for a positive amount below one cent, otherwise two decimals.
 */
export function formatUsd(usd: number): string {
  if (!usd || usd <= 0) return '$0.00';
  if (usd < 0.01) return '<$0.01';
  return `$${usd.toFixed(2)}`;
}

/**
 * Formats a clock time for the Time column.
 * @param iso An ISO timestamp.
 * @returns The local date and time, or an em dash when unreadable.
 */
export function formatStepTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

/**
 * The stable key of one step visit.
 * @param item Any object with a node id and visit.
 * @returns `nodeId#visit`.
 */
export function stepKey(item: { nodeId: string; visit: number }): string {
  return `${item.nodeId}#${item.visit}`;
}

/** Display words for the states the Gateway reports. */
const STATE_LABEL: Readonly<Record<string, string>> = { WaitingOnApproval: 'Waiting on approval' };

/**
 * The chips of a step's Outcome column.
 * @param item The step.
 * @param issues The run's issues (all of them; this picks the ones for the step).
 * @returns The outcome chip first, then at most one problem chip.
 * @remarks
 * Steps:
 * 1. The outcome chip: Succeeded is green, Failed red, anything still going is neutral (Running) or info (waiting).
 * 2. When the step has problems: an agent with refused tool calls gets a red "Refused" chip; a step with an
 *    artifact-store issue gets an amber "Not saved" chip; any other problem on a step that did not fail gets an amber "Problems" chip.
 */
export function stepChips(item: RunStepItemDto, issues: readonly RunIssueDto[]): StepChipSpec[] {
  const label = STATE_LABEL[item.outcome] ?? item.outcome;
  const tone: ChipTone = item.outcome === 'Succeeded' ? 'success' : item.outcome === 'Failed' ? 'danger' : item.outcome === 'Running' ? 'neutral' : 'info';
  const chips: StepChipSpec[] = [{ label, tone }];
  if (!item.hasProblems) return chips;
  const mine = issues.filter((i) => i.nodeId === item.nodeId && i.visit === item.visit);
  if ((item.agent?.refusedToolCalls ?? 0) > 0) chips.push({ label: 'Refused', tone: 'danger' });
  else if (mine.some((i) => i.code === 'ARTIFACT_STORE_NOT_CONFIGURED')) chips.push({ label: 'Not saved', tone: 'warning' });
  else if (item.outcome !== 'Failed') chips.push({ label: 'Problems', tone: 'warning' });
  return chips;
}
