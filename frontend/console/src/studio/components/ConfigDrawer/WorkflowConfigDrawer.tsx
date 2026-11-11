// File: WorkflowConfigDrawer.tsx
// Added 2026-10-30 (Workflow Studio UX pass), per the user's own request: "after workflow is
// generated, Show a small snipper of the yaml or json format on how these are configured." Shows
// the REAL wire shape (graphDocumentMapper.toSaveDraftHttpRequest's output) - exactly what
// Publish actually sends to the Registry - never a separately-invented preview format that could
// drift from what gets persisted. JSON, not YAML: this is genuinely the graph's native
// representation (SaveDraftHttpRequest's own JSON shape); fabricating a YAML view of a format that
// doesn't exist server-side would show something other than "how these are configured."
//
// Extended (Studio feature pass): Export downloads that same JSON, and Import accepts pasted text or a
// .json file. Imported text is untrusted: it goes through parseGraphImport (size/shape/known-node-type
// validation, JSON.parse only) and is only handed to the page, which applies it as a single undoable step.
// Updated 2026-11-08 (build-console-design-system review): close uses the shared ghost icon button.

import { useRef, useState } from 'react';
import { IconCheck, IconCopy, IconX } from '../../../components/icons';
import { toSaveDraftHttpRequest } from '../../domain/serialization/graphDocumentMapper';
import { MAX_IMPORT_CHARS, parseGraphImport } from '../../domain/serialization/graphImport';
import type { WorkflowGraph } from '../../domain/types';
import { CodeBlock } from '../../../components/ui/CodeBlock';

/** Props for the drawer. */
export interface WorkflowConfigDrawerProps {
  readonly graph: WorkflowGraph;
  readonly onClose: () => void;
  /** Node type ids an import may use; when absent, import is hidden. */
  readonly knownNodeTypeIds?: ReadonlySet<string>;
  /** Receives a validated imported graph; the page replaces the canvas as one undo step. */
  readonly onImportGraph?: (graph: WorkflowGraph) => void;
  /** True when the canvas has real content, so an import needs a confirm step. */
  readonly canvasHasContent?: boolean;
  /** Used for the downloaded file name. */
  readonly exportName?: string;
}

/** A bottom drawer showing the current graph's real JSON wire shape, with copy, export and import. */
export function WorkflowConfigDrawer({ graph, onClose, knownNodeTypeIds, onImportGraph, canvasHasContent = false, exportName }: WorkflowConfigDrawerProps) {
  const [copied, setCopied] = useState(false);
  const [importOpen, setImportOpen] = useState(false);
  const [importText, setImportText] = useState('');
  const [importErrors, setImportErrors] = useState<readonly string[]>([]);
  const [confirming, setConfirming] = useState(false);
  const fileRef = useRef<HTMLInputElement | null>(null);

  // authorId is a request-only field (never part of the stored graph document itself - see
  // graphDocumentMapper.ts's own GraphDocumentHttpResponseJson comment) - omitted here since this
  // is "how the workflow is configured," not "who is about to publish it."
  const { authorId: _authorId, ...configOnly } = toSaveDraftHttpRequest(graph, '');
  const json = JSON.stringify(configOnly, null, 2);

  /** Copies the graph JSON, showing a brief confirmation. */
  async function handleCopy() {
    try {
      await navigator.clipboard.writeText(json);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // Clipboard access can be denied by the browser - the text is still fully selectable/visible below, so this is a non-fatal convenience failure.
    }
  }

  /** Downloads the JSON as a file via a temporary object URL (revoked immediately; no data leaves the browser). */
  function handleExport() {
    const safeName = (exportName ?? 'workflow').replace(/[^a-zA-Z0-9._-]+/g, '-').slice(0, 80) || 'workflow';
    const url = URL.createObjectURL(new Blob([json], { type: 'application/json' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `${safeName}.json`;
    document.body.appendChild(link);
    link.click();
    link.remove();
    URL.revokeObjectURL(url);
  }

  /** Reads a chosen file as text into the box. Size is checked BEFORE reading so a huge file is never loaded into memory. */
  async function handleFile(file: File | undefined) {
    if (!file) return;
    if (file.size > MAX_IMPORT_CHARS * 2) {
      setImportErrors([`The file is too large to import (${Math.round(file.size / 1024)} KB).`]);
      return;
    }
    setImportText(await file.text());
    setImportErrors([]);
    setConfirming(false);
  }

  /** Validates, then (after confirmation when the canvas has content) hands the graph to the page. */
  function handleApplyImport() {
    if (!knownNodeTypeIds || !onImportGraph) return;
    const result = parseGraphImport(importText, knownNodeTypeIds);
    if (!result.ok) {
      setImportErrors(result.errors);
      setConfirming(false);
      return;
    }
    if (canvasHasContent && !confirming) {
      setImportErrors([]);
      setConfirming(true);
      return;
    }
    onImportGraph(result.graph);
    setImportText('');
    setImportErrors([]);
    setConfirming(false);
    setImportOpen(false);
  }

  const canImport = !!knownNodeTypeIds && !!onImportGraph;

  return (
    <div className={`flex ${importOpen ? 'h-80' : 'h-56'} flex-col border-t border-line bg-surface-2`}>
      <div className="flex items-center justify-between border-b border-line px-3 py-1.5">
        <span className="text-xs font-semibold uppercase tracking-wide text-ink-soft">Workflow configuration (JSON)</span>
        <div className="flex items-center gap-1">
          <button type="button" onClick={handleCopy} className="btn-secondary px-2 py-1 text-xs">
            {copied ? <IconCheck size={13} /> : <IconCopy size={13} />}
            {copied ? 'Copied' : 'Copy'}
          </button>
          <button type="button" onClick={handleExport} className="btn-secondary px-2 py-1 text-xs">
            Export
          </button>
          {canImport && (
            <button type="button" onClick={() => setImportOpen((v) => !v)} aria-pressed={importOpen} className="btn-secondary px-2 py-1 text-xs">
              Import
            </button>
          )}
          <button type="button" onClick={onClose} aria-label="Close configuration panel" className="btn-ghost btn-icon btn-sm">
            <IconX size={14} />
          </button>
        </div>
      </div>
      {importOpen && canImport ? (
        <div className="flex flex-1 min-h-0 flex-col gap-2 px-3 py-2">
          <textarea
            aria-label="Workflow JSON to import"
            className="field-input min-h-0 flex-1 font-mono text-xs"
            spellCheck={false}
            placeholder='Paste exported workflow JSON here, or choose a .json file. {"startNodeId": "...", "nodes": [...], "edges": [...]}'
            value={importText}
            onChange={(e) => {
              setImportText(e.target.value);
              setImportErrors([]);
              setConfirming(false);
            }}
          />
          {importErrors.length > 0 && (
            <ul role="alert" className="max-h-16 overflow-y-auto text-xs text-danger">
              {importErrors.map((e, i) => (
                <li key={i}>{e}</li>
              ))}
            </ul>
          )}
          {confirming && <p className="text-xs text-warning">This replaces everything on the canvas. You can undo it. Click “Replace canvas” to continue.</p>}
          <div className="flex items-center gap-2">
            <input ref={fileRef} type="file" accept=".json,application/json" className="hidden" onChange={(e) => void handleFile(e.target.files?.[0])} />
            <button type="button" className="btn-secondary px-2 py-1 text-xs" onClick={() => fileRef.current?.click()}>
              Choose file…
            </button>
            <div className="flex-1" />
            <button type="button" className="btn-secondary px-2 py-1 text-xs" onClick={() => setImportOpen(false)}>
              Cancel
            </button>
            <button type="button" className="btn-primary px-3 py-1 text-xs" disabled={importText.trim().length === 0} onClick={handleApplyImport}>
              {confirming ? 'Replace canvas' : 'Import'}
            </button>
          </div>
        </div>
      ) : (
        <div className="flex min-h-0 flex-1 flex-col px-3 py-2">
          <CodeBlock code={json} language="json" label="Workflow configuration JSON" toolbar={false} maxHeightClass="max-h-none" className="flex-1" />
        </div>
      )}
    </div>
  );
}
