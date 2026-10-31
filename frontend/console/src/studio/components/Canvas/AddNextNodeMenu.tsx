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

import { useEffect, useRef } from 'react';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './layout';

const MENU_WIDTH = 200;
const MENU_MAX_HEIGHT = 260;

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
 * 2. List every registered node type as a compact button; clicking one calls onSelectType and
 *    lets the caller close the menu (mirrors NodePalette.tsx's own iteration, smaller chrome).
 * 3. Close on Escape or a click outside the popover - a real popover, not a modal: the canvas
 *    behind it stays fully visible and interactive.
 */
export function AddNextNodeMenu({ anchorPosition, nodeTypes, onSelectType, onClose }: AddNextNodeMenuProps) {
  const containerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    function handlePointerDown(e: PointerEvent) {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) {
        onClose();
      }
    }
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
        className="studio-node-enter max-h-[260px] w-[200px] overflow-y-auto rounded-md border border-line bg-surface p-1.5 shadow-lg"
      >
        <p className="px-1.5 pb-1 pt-0.5 text-[10px] font-semibold uppercase tracking-wide text-ink-muted">Add next step</p>
        {Array.from(nodeTypes.values()).map((definition) => (
          <button
            key={definition.typeId}
            type="button"
            onClick={() => onSelectType(definition.typeId)}
            className="block w-full rounded-sm px-2 py-1.5 text-left text-xs text-ink hover:bg-accent-tint hover:text-accent"
          >
            {definition.displayName}
          </button>
        ))}
      </div>
    </foreignObject>
  );
}
