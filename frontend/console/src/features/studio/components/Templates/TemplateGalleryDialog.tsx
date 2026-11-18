// File: TemplateGalleryDialog.tsx
// The starter gallery, shown when an empty workflow is opened and from the toolbar's More menu.
// Choosing a template on a non-empty canvas asks for confirmation first (it replaces the graph); the
// replacement itself is one undo step, applied by the page via APPLY_BATCH.

import { useState } from 'react';
import { Dialog } from '../../../components/Dialog';
import { WORKFLOW_TEMPLATES, type WorkflowTemplate } from '../../domain/templates/workflowTemplates';

/** Props for {@link TemplateGalleryDialog}. */
export interface TemplateGalleryDialogProps {
  /** True when the canvas has real content, so applying needs confirmation. */
  readonly canvasHasContent: boolean;
  readonly onApply: (template: WorkflowTemplate) => void;
  readonly onClose: () => void;
}

/** Modal gallery of starter templates. */
export function TemplateGalleryDialog({ canvasHasContent, onApply, onClose }: TemplateGalleryDialogProps) {
  const [pending, setPending] = useState<WorkflowTemplate | null>(null);

  /** Applies a template, asking first if it would replace work already on the canvas. */
  function choose(template: WorkflowTemplate): void {
    if (canvasHasContent) setPending(template);
    else onApply(template);
  }

  if (pending) {
    return (
      <Dialog title="Replace the current workflow?" onClose={() => setPending(null)}>
        <p className="mb-4 text-sm text-ink-soft">
          Applying “{pending.name}” replaces everything on the canvas. You can undo this with Undo.
        </p>
        <div className="flex justify-end gap-2">
          <button type="button" className="btn-secondary px-3 py-1 text-sm" onClick={() => setPending(null)}>
            Cancel
          </button>
          <button type="button" className="btn-primary px-3 py-1 text-sm" onClick={() => onApply(pending)}>
            Replace
          </button>
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog title="Start from a template" onClose={onClose}>
      <ul className="flex max-h-[60vh] flex-col gap-2 overflow-y-auto">
        {WORKFLOW_TEMPLATES.map((t) => (
          <li key={t.id}>
            <button
              type="button"
              onClick={() => choose(t)}
              className="w-full rounded-md border border-line bg-surface p-3 text-left hover:bg-surface-2"
              data-testid={`template-${t.id}`}
            >
              <span className="block text-sm font-semibold text-ink">{t.name}</span>
              <span className="block text-xs text-ink-soft">{t.description}</span>
              <span className="mt-1 block text-[11px] text-ink-muted">
                {t.graph.nodes.length} nodes · {t.graph.edges.length} connections
              </span>
            </button>
          </li>
        ))}
      </ul>
      <div className="mt-3 flex justify-end">
        <button type="button" className="btn-secondary px-3 py-1 text-sm" onClick={onClose}>
          Start blank
        </button>
      </div>
    </Dialog>
  );
}
