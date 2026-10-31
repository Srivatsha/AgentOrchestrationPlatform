// File: WorkflowConfigDrawer.tsx
// Added 2026-10-30 (Workflow Studio UX pass), per the user's own request: "after workflow is
// generated, Show a small snipper of the yaml or json format on how these are configured." Shows
// the REAL wire shape (graphDocumentMapper.toSaveDraftHttpRequest's output) - exactly what
// Publish actually sends to the Registry - never a separately-invented preview format that could
// drift from what gets persisted. JSON, not YAML: this is genuinely the graph's native
// representation (SaveDraftHttpRequest's own JSON shape); fabricating a YAML view of a format that
// doesn't exist server-side would show something other than "how these are configured."

import { useState } from 'react';
import { IconCheck, IconCopy, IconX } from '../../../components/icons';
import { toSaveDraftHttpRequest } from '../../domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../../domain/types';

/** Props for the drawer. */
export interface WorkflowConfigDrawerProps {
  readonly graph: WorkflowGraph;
  readonly onClose: () => void;
}

/** A bottom drawer showing the current graph's real JSON wire shape, with a copy button. */
export function WorkflowConfigDrawer({ graph, onClose }: WorkflowConfigDrawerProps) {
  const [copied, setCopied] = useState(false);

  // authorId is a request-only field (never part of the stored graph document itself - see
  // graphDocumentMapper.ts's own GraphDocumentHttpResponseJson comment) - omitted here since this
  // is "how the workflow is configured," not "who is about to publish it."
  const { authorId: _authorId, ...configOnly } = toSaveDraftHttpRequest(graph, '');
  const json = JSON.stringify(configOnly, null, 2);

  async function handleCopy() {
    try {
      await navigator.clipboard.writeText(json);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // Clipboard access can be denied by the browser - the text is still fully selectable/visible below, so this is a non-fatal convenience failure.
    }
  }

  return (
    <div className="flex h-56 flex-col border-t border-line bg-surface-2">
      <div className="flex items-center justify-between border-b border-line px-3 py-1.5">
        <span className="text-xs font-semibold uppercase tracking-wide text-ink-soft">Workflow configuration (JSON)</span>
        <div className="flex items-center gap-1">
          <button type="button" onClick={handleCopy} className="btn-secondary px-2 py-1 text-xs">
            {copied ? <IconCheck size={13} /> : <IconCopy size={13} />}
            {copied ? 'Copied' : 'Copy'}
          </button>
          <button type="button" onClick={onClose} aria-label="Close configuration panel" className="rounded-sm p-1 text-ink-muted hover:bg-surface hover:text-ink">
            <IconX size={14} />
          </button>
        </div>
      </div>
      <pre className="flex-1 overflow-auto px-3 py-2 font-mono text-xs text-ink">
        <code>{json}</code>
      </pre>
    </div>
  );
}
