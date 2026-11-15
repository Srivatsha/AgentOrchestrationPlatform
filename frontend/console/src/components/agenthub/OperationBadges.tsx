/**
 * File: OperationBadges.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). The small labels an operation carries: Available or Planned
 * (a Planned operation has a dashed border and says it cannot run, so it never reads as usable, and the state is
 * a word, never colour alone), the High-risk flag, and the Read or Write side effect. Colours come from the shared
 * tone classes; the dashed outline follows the flow atlas' solid-versus-dashed language (settled versus not yet).
 */
import type { OperationRisk, OperationSideEffect, OperationStatus } from '../../api/IConnectorOperationsClient';
import { TONE_CLASSES, type BadgeTone } from '../StatusBadgeRegistry';

const PILL = 'inline-flex items-center rounded-sm px-2 py-0.5 text-xs font-medium';

/**
 * The Available or Planned badge.
 * @param props The status and whether to spell out what it means.
 * @returns "Available" (solid, success) or "Planned" (dashed outline, neutral); with `explain` Planned reads "Planned: described only, cannot run yet".
 */
export function OperationStatusBadge({ status, explain = false }: { status: OperationStatus; explain?: boolean }) {
  if (status === 'Available') return <span className={`${PILL} ${TONE_CLASSES.success}`}>Available</span>;
  return (
    <span className={`${PILL} border border-dashed border-ink-muted bg-surface-2 text-ink-soft`} title="Described only: the platform has no runtime for this operation yet">
      {explain ? 'Planned: described only, cannot run yet' : 'Planned'}
    </span>
  );
}

/**
 * The High-risk flag.
 * @param props The risk.
 * @returns A danger-toned "High risk" pill, or nothing for Normal.
 */
export function OperationRiskBadge({ risk }: { risk: OperationRisk }) {
  if (risk !== 'High') return null;
  return <span className={`${PILL} ${TONE_CLASSES.danger}`}>High risk</span>;
}

/**
 * The side-effect indicator.
 * @param props The side effect.
 * @returns "Writes" (warning tone: it changes something outside the platform) or "Read only" (neutral).
 */
export function OperationSideEffectBadge({ sideEffect }: { sideEffect: OperationSideEffect }) {
  const tone: BadgeTone = sideEffect === 'Write' ? 'warning' : 'neutral';
  return <span className={`${PILL} ${TONE_CLASSES[tone]}`}>{sideEffect === 'Write' ? 'Writes' : 'Read only'}</span>;
}
