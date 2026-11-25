// File: AddNextNodeMenu.tsx
// Added 2026-10-30 (Workflow Studio UX pass), per the user's own feedback: "Not user friendly
// node generation at all. This should be very seamless like how flowable engine works." Replaces
// the old two-step flow (open a full-screen Dialog, pick a type, then separately toggle "Connect
// nodes" mode and click two nodes) with Flowable's own single-click pattern: a small "+" affordance
// on each node (NodeShape.tsx) opens this compact, anchored popover right next to it; picking a
// type creates the new node AND its connecting edge in one action (see
// WorkflowStudioPage.tsx's handleAddNextNode). Rendered via <foreignObject> so it lives in the
// same SVG user-space coordinate system as the node it is anchored to - no separate CSS transform
// math needed to keep it visually attached regardless of the canvas's own viewBox scaling.

import { useEffect, useMemo, useRef, useState } from 'react';
import { groupNodeTypes } from '../../domain/nodeTypes/paletteGrouping';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { NodeTypeIcon } from './nodeTypeIcons';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './layout';

const MENU_WIDTH = 200;
const MENU_MAX_HEIGHT = 320;

/** Props for the popover. */
export interface AddNextNodeMenuProps {
  readonly anchorPosition: NodePosition;
  readonly nodeTypes: NodeTypeRegistry;
  readonly onSelectType: (typeId: string) => void;
  readonly onClose: () => void;
}

/**
 * A small, anchored node-type picker - the "add the next step" popover.
 *
 * Steps:
 * 1. Position a <foreignObject> just to the right of the anchor node, in the same SVG user-space
 *    coordinates layout.ts already computed for it.
 * 2. Show a search box (focused on open) and every matching registered node type as a compact
 *    button under section headings -- the same filtering/grouping NodePalette.tsx uses, via
 *    nodeTypes/paletteGrouping.ts; clicking one calls onSelectType and lets the caller close the
 *    menu.
 * 3. Close on Escape or a click outside the popover - a real popover, not a modal: the canvas
 *    behind it stays fully visible and interactive.
 */
export function AddNextNodeMenu({ anchorPosition, nodeTypes, onSelectType, onClose }: AddNextNodeMenuProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const [query, setQuery] = useState('');
  const groups = useMemo(() => groupNodeTypes(nodeTypes, query), [nodeTypes, query]);

  useEffect(() => {
    /** Closes the menu on a press outside it, like any popup menu. */
    function handlePointerDown(e: PointerEvent) {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) {
        onClose();
      }
    }
    /** Closes the menu on Escape. */
    function handleKeyDown(e: KeyboardEvent) {
      if (e.key === 'Escape') {
        onClose();
      }
    }
    document.addEventListener('pointerdown', handlePointerDown);
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('pointerdown', handlePointerDown);
      document.removeEventListener('keydown', handleKeyDown);
    };
  }, [onClose]);

  const x = anchorPosition.x + NODE_WIDTH + 12;
  const y = Math.max(0, anchorPosition.y + NODE_HEIGHT / 2 - 24);

  return (
    <foreignObject x={x} y={y} width={MENU_WIDTH} height={MENU_MAX_HEIGHT} className="overflow-visible">
      <div
        ref={containerRef}
        className="studio-node-enter max-h-[320px] w-[200px] overflow-y-auto rounded-md border border-line bg-surface p-1.5 shadow-lg"
      >
        <p className="px-1.5 pb-1 pt-0.5 text-[10px] font-semibold uppercase tracking-wide text-ink-muted">Add next step</p>
        <input
          type="search"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          placeholder="Search…"
          aria-label="Search node types"
          autoFocus
          className="mb-1 w-full rounded-sm border border-line bg-surface px-1.5 py-1 text-xs text-ink placeholder:text-ink-muted"
        />
        {groups.length === 0 && <p className="px-2 py-1.5 text-xs text-ink-muted">No matches.</p>}
        {groups.map((group) => (
          <div key={group.title} role="group" aria-label={group.title}>
            <p className="px-1.5 pb-0.5 pt-1.5 text-[9px] font-semibold uppercase tracking-wide text-ink-muted">{group.title}</p>
            {group.definitions.map((definition) => (
              <button
                key={definition.typeId}
                type="button"
                onClick={() => onSelectType(definition.typeId)}
                className="flex w-full items-center gap-2 rounded-sm px-2 py-1.5 text-left text-xs text-ink hover:bg-accent-tint hover:text-accent"
              >
                <NodeTypeIcon typeId={definition.typeId} size={14} className="flex-none text-ink-muted" />
                {definition.displayName}
              </button>
            ))}
          </div>
        ))}
      </div>
    </foreignObject>
  );
}
