// File: CanvasTools.tsx
// The canvas-overlay tool strip that sits next to the zoom bar: "Fit" (zoom/scroll so the whole
// graph is visible), "Tidy" (discard hand-placed positions, back to the auto layout), and a node
// search box (Ctrl+F focuses it; picking a result selects the node and scrolls it into view).
// Lives in the canvas overlay, not StudioToolbar, because these act on the VIEW of the graph rather
// than on the workflow's lifecycle. Updated 2026-11-25 (build-canvas-connectors): a "Show dots" toggle for the dot grid.

import { useMemo, useState, type RefObject } from 'react';
import type { GraphNode } from '../../domain/types';
import type { LayoutSaveStatus } from '../../state/useCanvasLayout';
import { searchNodes } from './nodeSearch';

/** Props for the tool strip. */
export interface CanvasToolsProps {
  readonly nodes: readonly GraphNode[];
  readonly onFit: () => void;
  readonly onTidy: () => void;
  /** Tidy is meaningless with no hand-placed positions. */
  readonly tidyDisabled: boolean;
  readonly layoutSaveStatus: LayoutSaveStatus;
  /** Picking a search result: select it and scroll it into view. */
  readonly onPickNode: (nodeId: string) => void;
  /** Lets the page focus the search box from the Ctrl+F shortcut. */
  readonly searchInputRef: RefObject<HTMLInputElement | null>;
  /** Whether the dot grid is shown (remembered per user by the page). */
  readonly showDots: boolean;
  readonly onToggleDots: () => void;
}

const SAVE_STATUS_LABEL: Record<LayoutSaveStatus, string | null> = {
  idle: null,
  saving: 'Saving layout...',
  saved: 'Layout saved',
  error: 'Layout not saved',
};

/**
 * Renders the tool strip and its search dropdown.
 *
 * Steps:
 * 1. Fit / Tidy are plain buttons with text labels and a tooltip (icon-only controls would need
 *    extra ARIA; text keeps them scannable for an ops audience).
 * 2. The search input filters live via searchNodes; ArrowUp/Down move the highlight, Enter picks
 *    it, Escape clears and closes. Results are a listbox so assistive tech announces them.
 * 3. "Show dots" is a toggle button (aria-pressed) that shows or hides the dot grid.
 * 4. A tiny status line reports layout persistence (saving/saved/error) so a failed save is never
 *    silent - positions are a convenience, so it never blocks, only informs.
 */
export function CanvasTools({ nodes, onFit, onTidy, tidyDisabled, layoutSaveStatus, onPickNode, searchInputRef, showDots, onToggleDots }: CanvasToolsProps) {
  const [query, setQuery] = useState('');
  const [highlight, setHighlight] = useState(0);
  const [open, setOpen] = useState(false);

  const results = useMemo(() => searchNodes(nodes, query), [nodes, query]);
  const statusLabel = SAVE_STATUS_LABEL[layoutSaveStatus];

  /** Jumps to the chosen search result and clears the search. */
  const pick = (nodeId: string) => {
    onPickNode(nodeId);
    setQuery('');
    setOpen(false);
    searchInputRef.current?.blur();
  };

  return (
    <div className="flex items-center gap-1 rounded-md border border-border bg-surface p-1 shadow-sm">
      {statusLabel && (
        <span
          role="status"
          className={`px-1.5 text-[11px] ${layoutSaveStatus === 'error' ? 'text-danger' : 'text-ink-muted'}`}
          data-testid="layout-save-status"
        >
          {statusLabel}
        </span>
      )}

      <div className="relative">
        <input
          ref={searchInputRef}
          type="search"
          value={query}
          placeholder="Find node (Ctrl+F)"
          aria-label="Find node"
          role="combobox"
          aria-expanded={open && results.length > 0}
          aria-controls="canvas-node-search-results"
          aria-autocomplete="list"
          data-testid="canvas-node-search"
          className="h-7 w-44 rounded-sm border border-line bg-surface px-2 text-xs text-ink placeholder:text-ink-muted focus:border-accent focus:outline-none"
          onChange={(e) => {
            setQuery(e.target.value);
            setHighlight(0);
            setOpen(true);
          }}
          onFocus={() => setOpen(true)}
          onBlur={() => window.setTimeout(() => setOpen(false), 120)}
          onKeyDown={(e) => {
            if (e.key === 'ArrowDown') {
              e.preventDefault();
              setHighlight((h) => Math.min(results.length - 1, h + 1));
            } else if (e.key === 'ArrowUp') {
              e.preventDefault();
              setHighlight((h) => Math.max(0, h - 1));
            } else if (e.key === 'Enter' && results[highlight]) {
              e.preventDefault();
              pick(results[highlight].nodeId);
            } else if (e.key === 'Escape') {
              setQuery('');
              setOpen(false);
              e.currentTarget.blur();
            }
          }}
        />
        {open && results.length > 0 && (
          <ul
            id="canvas-node-search-results"
            role="listbox"
            className="absolute bottom-full right-0 mb-1 max-h-60 w-64 overflow-y-auto rounded-md border border-border bg-surface py-1 shadow-lg"
          >
            {results.map((result, index) => (
              <li
                key={result.nodeId}
                role="option"
                aria-selected={index === highlight}
                className={`cursor-pointer px-2 py-1 text-xs ${index === highlight ? 'bg-accent-tint text-accent' : 'text-ink hover:bg-surface-2'}`}
                // mousedown (not click) so it fires before the input's blur closes the list.
                onMouseDown={(e) => {
                  e.preventDefault();
                  pick(result.nodeId);
                }}
              >
                <span className="block truncate">{result.label}</span>
                <span className="block truncate text-[10px] text-ink-muted">{result.nodeType}</span>
              </li>
            ))}
          </ul>
        )}
      </div>

      <button
        type="button"
        onClick={onFit}
        title="Fit the whole graph to the screen"
        aria-label="Fit graph to screen"
        data-testid="canvas-fit"
        className="h-7 rounded-sm px-2 text-xs text-ink hover:bg-surface-2"
      >
        Fit
      </button>
      <button
        type="button"
        onClick={onTidy}
        disabled={tidyDisabled}
        title="Discard hand-placed positions and return to the automatic layout"
        aria-label="Tidy layout"
        data-testid="canvas-tidy"
        className="h-7 rounded-sm px-2 text-xs text-ink hover:bg-surface-2 disabled:opacity-40"
      >
        Tidy
      </button>
      <button
        type="button"
        onClick={onToggleDots}
        aria-pressed={showDots}
        title={showDots ? 'Hide the dot grid' : 'Show the dot grid'}
        data-testid="canvas-dots"
        className={`h-7 rounded-sm px-2 text-xs hover:bg-surface-2 ${showDots ? 'bg-accent-tint text-accent' : 'text-ink'}`}
      >
        Show dots
      </button>
    </div>
  );
}
