// File: AiEditPreviewCard.tsx
// The "review before applying" card shown in the transcript when the assistant proposes graph
// changes. Each change is a checkbox line in plain language; the author can Apply selected,
// Apply all, or Discard. A subset that would leave the graph invalid (e.g. a connection kept
// while the node it points at is unchecked, or a new node left unreachable from start) disables
// Apply selected and says why - the same rules as the all-at-once path, evaluated by the parent
// via validateSelection. Applying is still one APPLY_BATCH (one undo step); this component is
// presentation only and owns no graph logic.
// Updated 2026-11-29 (17e): optional `notes` list what the by-name resolver did (a reference it resolved, or one it refused and why),
// shown under the changes so the author sees them before choosing to apply.

import { IconCheck } from '@/shared/ui/icons';
import type { AiSelectionResult } from '../../domain/aiEditing/aiEditPreview';
import type { ReferenceNote } from '../../domain/aiEditing/projectContext';

/** Lifecycle of one proposal card. */
export type ProposalStatus = 'pending' | 'applied' | 'discarded';

interface AiEditPreviewCardProps {
  /** One human-readable line per proposed change, same order as the operations. */
  readonly descriptions: readonly string[];
  /** Indexes currently ticked. */
  readonly selected: ReadonlySet<number>;
  readonly status: ProposalStatus;
  /** Shown after a successful apply, e.g. "Applied: 2 nodes, 1 edge." */
  readonly appliedSummary?: string;
  /** What the by-name resolver did for this proposal (resolved names, refusals). Empty or absent: nothing to say. */
  readonly notes?: readonly ReferenceNote[];
  /** Validation of the CURRENT selection against the live graph. */
  readonly selectionResult: AiSelectionResult;
  /** Validation of applying every change against the live graph. */
  readonly allResult: AiSelectionResult;
  onToggle(index: number): void;
  onApplySelected(): void;
  onApplyAll(): void;
  onDiscard(): void;
}

/** Renders one proposal card. */
export function AiEditPreviewCard({
  descriptions,
  selected,
  status,
  appliedSummary,
  notes = [],
  selectionResult,
  allResult,
  onToggle,
  onApplySelected,
  onApplyAll,
  onDiscard,
}: AiEditPreviewCardProps) {
  const isPending = status === 'pending';
  const selectionInvalid = selectionResult.kind === 'invalid';

  return (
    <div
      className="self-stretch rounded-md border border-line bg-surface-raised px-3 py-2.5 flex flex-col gap-2"
      data-testid="ai-edit-preview"
      aria-label="Proposed workflow changes"
    >
      <div className="flex items-center justify-between gap-2">
        <h3 className="text-xs font-semibold text-ink">
          {status === 'applied' ? 'Changes applied' : status === 'discarded' ? 'Changes discarded' : `Proposed changes (${descriptions.length})`}
        </h3>
        {status === 'applied' && <IconCheck size={13} className="text-success" />}
      </div>

      <ul className="flex flex-col gap-1">
        {descriptions.map((description, index) => (
          <li key={index}>
            <label className={`flex items-start gap-2 text-xs ${isPending ? 'cursor-pointer text-ink' : 'text-ink-soft'}`}>
              <input
                type="checkbox"
                className="mt-0.5 accent-accent"
                checked={selected.has(index)}
                disabled={!isPending}
                onChange={() => onToggle(index)}
                data-testid={`ai-edit-change-${index}`}
              />
              <span className={!isPending && status === 'discarded' ? 'line-through' : undefined}>{description}</span>
            </label>
          </li>
        ))}
      </ul>

      {notes.length > 0 && (
        <ul className="flex flex-col gap-0.5" data-testid="ai-edit-reference-notes" aria-label="How names were matched">
          {notes.map((note, index) => (
            <li key={index} className={`text-xs ${note.kind === 'refused' ? 'text-warning' : 'text-ink-soft'}`} data-kind={note.kind}>
              {note.kind === 'refused' ? 'Not set: ' : 'Matched: '}
              {note.text}
            </li>
          ))}
        </ul>
      )}

      {isPending && selectionInvalid && (
        <p role="alert" className="text-xs text-danger" data-testid="ai-edit-selection-error">
          This selection can&apos;t be applied: {selectionResult.errors.join(' ')}
        </p>
      )}
      {status === 'applied' && appliedSummary && <p className="text-xs text-success">{appliedSummary}</p>}

      {isPending && (
        <div className="flex flex-wrap gap-2">
          <button
            type="button"
            className="btn-primary px-2.5 py-1 text-xs disabled:opacity-50"
            disabled={selectionResult.kind !== 'ok'}
            onClick={onApplySelected}
          >
            Apply selected
          </button>
          <button type="button" className="btn-secondary px-2.5 py-1 text-xs disabled:opacity-50" disabled={allResult.kind !== 'ok'} onClick={onApplyAll}>
            Apply all
          </button>
          <button type="button" className="btn-secondary px-2.5 py-1 text-xs" onClick={onDiscard}>
            Discard
          </button>
        </div>
      )}
    </div>
  );
}
