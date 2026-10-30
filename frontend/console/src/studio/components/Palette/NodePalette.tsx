// File: NodePalette.tsx
// The node palette - one "Add" control per registered INodeTypeDefinition, never a hardcoded
// list: iterating `nodeTypes` (built by buildNodeTypeRegistry, seeded from the real connector
// catalog for toolkit.http) means a new node type registration appears here automatically.

import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';

/** Props for the palette. */
export interface NodePaletteProps {
  readonly nodeTypes: NodeTypeRegistry;
  readonly onAddNode: (typeId: string) => void;
  readonly catalogStatus: 'loading' | 'ready' | 'error';
  readonly catalogErrorMessage?: string;
}

/**
 * Renders one button per registered node type.
 *
 * Steps:
 * 1. List every INodeTypeDefinition currently in the registry, grouped visually by nothing more
 *    than iteration order (action types first, by construction order in buildNodeTypeRegistry).
 * 2. Surface the connector-catalog load state inline (loading/error), per this chunk's own AX bar:
 *    a degraded palette must say so, not silently look identical to a healthy one.
 */
export function NodePalette({ nodeTypes, onAddNode, catalogStatus, catalogErrorMessage }: NodePaletteProps) {
  return (
    <nav aria-label="Node palette" className="flex flex-col gap-2 p-3 border-r border-line bg-surface-2 h-full overflow-y-auto">
      <h2 className="text-xs uppercase tracking-wide text-ink-soft font-semibold">Palette</h2>

      {catalogStatus === 'loading' && <p className="text-xs text-ink-muted">Loading connector catalog…</p>}
      {catalogStatus === 'error' && (
        <p className="text-xs text-danger" role="alert">
          Connector catalog unavailable ({catalogErrorMessage}) — toolkit.http's Connector field is unconstrained until the Gateway is reachable.
        </p>
      )}

      {Array.from(nodeTypes.values()).map((definition) => (
        <button
          key={definition.typeId}
          type="button"
          onClick={() => onAddNode(definition.typeId)}
          className="text-left text-sm px-3 py-2 rounded-md border border-border bg-surface text-ink hover:bg-surface-2"
          data-testid={`palette-add-${definition.typeId}`}
        >
          <span className="block font-medium">{definition.displayName}</span>
          <span className="block text-xs text-ink-muted">{definition.typeId}</span>
        </button>
      ))}
    </nav>
  );
}
