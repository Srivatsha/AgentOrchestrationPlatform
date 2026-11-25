// File: NodePalette.tsx
// The node palette - one "Add" control per registered INodeTypeDefinition, never a hardcoded
// list: iterating `nodeTypes` (built by buildNodeTypeRegistry, seeded from the real connector
// catalog for toolkit.http) means a new node type registration appears here automatically.
// With the list growing past a handful of types, it is searchable and grouped into sections
// (Actions / Logic / Human / Flow control) via nodeTypes/paletteGrouping.ts, shared with
// AddNextNodeMenu so the two pickers stay consistent.
// Updated 2026-11-14 (build-connector-operations-catalog): when `onShowReference` is given, each node carries an
// info button that opens the Node types reference at that type, and the header offers the whole reference.

import { useMemo, useState } from 'react';
import { IconInfo } from '@/shared/ui/icons';
import { NodeTypeIcon } from '../Canvas/nodeTypeIcons';
import { groupNodeTypes } from '../../domain/nodeTypes/paletteGrouping';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';

/** Props for the palette. */
export interface NodePaletteProps {
  readonly nodeTypes: NodeTypeRegistry;
  readonly onAddNode: (typeId: string) => void;
  readonly catalogStatus: 'loading' | 'ready' | 'error';
  readonly catalogErrorMessage?: string;
  /** Opens the Node types reference at a type (or at the list when null). Omit to hide the info affordances. */
  readonly onShowReference?: (typeId: string | null) => void;
}

/**
 * Renders a search box and one button per matching node type, under section headings.
 *
 * Steps:
 * 1. Filter the registry by the search text (display name, type id, sub-label, section) and group
 *    the matches into ordered sections - see groupNodeTypes.
 * 2. Surface the connector-catalog load state inline (loading/error), per this chunk's own AX bar:
 *    a degraded palette must say so, not silently look identical to a healthy one.
 * 3. Say so when the search matches nothing, rather than rendering an unexplained empty panel.
 */
export function NodePalette({ nodeTypes, onAddNode, catalogStatus, catalogErrorMessage, onShowReference }: NodePaletteProps) {
  const [query, setQuery] = useState('');
  const groups = useMemo(() => groupNodeTypes(nodeTypes, query), [nodeTypes, query]);

  return (
    <nav aria-label="Node palette" className="flex flex-col gap-2 p-3 border-r border-line bg-surface-2 h-full overflow-y-auto">
      <div className="flex items-center justify-between gap-2">
        <h2 className="text-xs uppercase tracking-wide text-ink-soft font-semibold">Palette</h2>
        {onShowReference && (
          <button type="button" onClick={() => onShowReference(null)} className="text-xs text-accent underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus" data-testid="palette-open-reference">
            Node types reference
          </button>
        )}
      </div>

      <input
        type="search"
        value={query}
        onChange={(e) => setQuery(e.target.value)}
        placeholder="Search node types…"
        aria-label="Search node types"
        data-testid="palette-search"
        className="w-full rounded-md border border-border bg-surface px-2 py-1.5 text-sm text-ink placeholder:text-ink-muted"
      />

      {catalogStatus === 'loading' && <p className="text-xs text-ink-muted">Loading connector catalog…</p>}
      {catalogStatus === 'error' && (
        <p className="text-xs text-danger" role="alert">
          Connector catalog unavailable ({catalogErrorMessage}) — toolkit.http's Connector field is unconstrained until the Gateway is reachable.
        </p>
      )}

      {groups.length === 0 && (
        <p className="text-xs text-ink-muted" data-testid="palette-no-results">
          No node types match “{query}”.
        </p>
      )}

      {groups.map((group) => (
        <section key={group.title} aria-label={group.title} className="flex flex-col gap-2" data-testid={`palette-group-${group.title}`}>
          <h3 className="pt-1 text-[10px] font-semibold uppercase tracking-wide text-ink-muted">{group.title}</h3>
          {group.definitions.map((definition) => (
            <div key={definition.typeId} className="flex items-stretch gap-1">
              <button
                type="button"
                onClick={() => onAddNode(definition.typeId)}
                className="flex-1 text-left text-sm px-3 py-2 rounded-md border border-border bg-surface text-ink hover:bg-surface-2"
                data-testid={`palette-add-${definition.typeId}`}
              >
                <span className="flex items-start gap-2">
                  <NodeTypeIcon typeId={definition.typeId} size={16} className="mt-0.5 flex-none text-ink-muted" />
                  <span className="min-w-0">
                    <span className="block font-medium">{definition.displayName}</span>
                    <span className="block text-xs text-ink-muted">{definition.typeId}</span>
                  </span>
                </span>
              </button>
              {onShowReference && (
                <button
                  type="button"
                  onClick={() => onShowReference(definition.typeId)}
                  aria-label={`About the ${definition.displayName} node type`}
                  title="About this node type"
                  className="flex items-center rounded-md border border-border bg-surface px-2 text-ink-soft hover:bg-surface-2 hover:text-ink focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
                  data-testid={`palette-info-${definition.typeId}`}
                >
                  <IconInfo size={14} aria-hidden />
                </button>
              )}
            </div>
          ))}
        </section>
      ))}
    </nav>
  );
}
