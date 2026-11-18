/**
 * File: OperationBadges.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). The small labels an operation carries: Available or Planned
 * (a Planned operation has a dashed border and says it cannot run, so it never reads as usable, and the state is
 * a word, never colour alone), the High-risk flag, and the "Changes data" flag shown only for a Write side effect. Colours come from the shared
 * tone classes; the dashed outline follows the flow atlas' solid-versus-dashed language (settled versus not yet).
 */
import type { OperationRisk, OperationSideEffect, OperationStatus } from '@/shared/api/IConnectorOperationsClient';
import { TONE_CLASSES, type BadgeTone } from '@/shared/ui/StatusBadgeRegistry';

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
 * The "Changes data" indicator (the plain-language form of a Write side effect; users never see the raw word).
 * @param props The side effect of an operation (`Read` or `Write`) or of a tool version (`ReadOnly` or `Write`).
 * @returns A warning-toned "Changes data" pill for Write, and nothing at all for a read.
 */
export function ChangesDataBadge({ sideEffect }: { sideEffect: OperationSideEffect | 'ReadOnly' }) {
  if (sideEffect !== 'Write') return null;
  const tone: BadgeTone = 'warning';
  return (
    <span className={`${PILL} ${TONE_CLASSES[tone]}`} title="Running this can change data in the target system">
      Changes data
    </span>
  );
}
