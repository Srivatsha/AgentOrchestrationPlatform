// File: FlowNodeFrame.tsx
// The generic wrapper around one node on the canvas: a focusable, labelled group at the node's
// position that handles everything about a node that is not what it looks like. It owns click and
// keyboard selection (Enter or Space; Shift, Ctrl or Cmd adds to the selection), pointer drag to
// reposition (telling a drag from a click by distance), the hover connection port on the side the
// flow leaves from, and the "valid drop target" highlight. What the node LOOKS like is a render
// function the host supplies, drawn in node-local coordinates (0,0 is the node's top-left).
//
// Drag-to-reposition: pointer-down starts tracking; once the pointer has moved more than a few CSS
// pixels the node follows it live, in canvas units (so it stays right at any zoom). The one click
// that trails a drag's pointer-up is swallowed so a drag never also selects. Keyboard use never goes
// through this machinery. The frame only reports intent (select, drag, move, connect); it saves nothing.

import { useRef, useState, type PointerEvent as ReactPointerEvent, type ReactNode } from 'react';
import { computeOutPortOffset } from './shapes';
import { clientToSvgPoint } from './svgCoordinates';
import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition, type Point, type ShapeKind } from './types';

/** How far the pointer must move (CSS pixels, so independent of zoom) before a press becomes a drag instead of a click. */
const DRAG_THRESHOLD_PX = 4;

/** What the host's node renderer is told about the node it is drawing. */
export interface FlowNodeRenderContext {
  readonly id: string;
  readonly position: NodePosition;
  readonly shape: ShapeKind;
  readonly direction: LayoutDirection;
  readonly selected: boolean;
  /** This node is the highlighted valid drop target of a connect or reconnect gesture. */
  readonly connectTarget: boolean;
  readonly readOnly: boolean;
  /** The pointer is over the node (or its port): a good moment to show authoring affordances. */
  readonly hovered: boolean;
  /** Keyboard focus is on the node or something inside it. */
  readonly focused: boolean;
  /** Where the outgoing connection port sits, in node-local coordinates. */
  readonly port: Point;
  /** Node box size, for drawing. */
  readonly width: number;
  readonly height: number;
}

/** Props for the frame. */
export interface FlowNodeFrameProps {
  readonly id: string;
  readonly position: NodePosition;
  readonly shape: ShapeKind;
  readonly direction: LayoutDirection;
  readonly ariaLabel: string;
  readonly selected: boolean;
  readonly connectTarget: boolean;
  readonly readOnly: boolean;
  /** Extra class for the group (the host uses it for an entrance animation or to fade a node). */
  readonly className?: string;
  /** Extra `data-*` attributes for the group, by full attribute name (for example `data-run-overlay`). */
  readonly attributes?: Readonly<Record<string, string | undefined>>;
  /** Draws the node's body; the frame places it and adds the connection port on top. */
  readonly renderContent: (context: FlowNodeRenderContext) => ReactNode;
  /** `additive` is true for a Shift, Ctrl or Cmd click or key press. */
  readonly onSelect: (nodeId: string, additive: boolean) => void;
  readonly onDragStart: (nodeId: string) => void;
  readonly onDragEnd: () => void;
  readonly onPositionChange: (nodeId: string, position: NodePosition) => void;
  /** The connection port was pressed: the canvas takes over the gesture. */
  readonly onConnectStart: (nodeId: string, e: ReactPointerEvent<SVGGElement>) => void;
}

/** What a drag needs to remember from the moment the pointer went down. */
interface DragState {
  readonly svg: SVGSVGElement;
  readonly startClientX: number;
  readonly startClientY: number;
  readonly startSvgX: number;
  readonly startSvgY: number;
  readonly startPosition: NodePosition;
  moved: boolean;
}

/**
 * Renders one node's frame and its body.
 *
 * Steps:
 * 1. Track hover and keyboard focus, and pass both, with the port position, to the host's renderer.
 * 2. Select on click or Enter/Space (`additive` with a modifier), except for the one click that trails a drag.
 * 3. Unless read-only: pointer-down records the start, pointer-move past the threshold reports `onDragStart` once and then the new position on every move, pointer-up ends the drag and swallows the trailing click.
 * 4. Unless read-only: draw the connection port (hollow ring, on the side the flow leaves from); pressing it starts a connect gesture.
 */
export function FlowNodeFrame({
  id,
  position,
  shape,
  direction,
  ariaLabel,
  selected,
  connectTarget,
  readOnly,
  className,
  attributes,
  renderContent,
  onSelect,
  onDragStart,
  onDragEnd,
  onPositionChange,
  onConnectStart,
}: FlowNodeFrameProps) {
  const dragStateRef = useRef<DragState | null>(null);
  const suppressNextClickRef = useRef(false);
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const port = computeOutPortOffset(shape, direction);

  /** Selects the node, unless this is the click that trails a drag. */
  const handleActivate = (additive: boolean) => {
    if (suppressNextClickRef.current) {
      suppressNextClickRef.current = false;
      return;
    }
    onSelect(id, additive);
  };

  /** Starts a possible drag; it only becomes one past the threshold, so a slightly shaky click still selects. */
  const handlePointerDown = (e: ReactPointerEvent<SVGGElement>) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    const svg = e.currentTarget.ownerSVGElement;
    if (!svg) return;
    const startPoint = clientToSvgPoint(svg, e.clientX, e.clientY);
    if (!startPoint) return;
    dragStateRef.current = { svg, startClientX: e.clientX, startClientY: e.clientY, startSvgX: startPoint.x, startSvgY: startPoint.y, startPosition: position, moved: false };
    e.currentTarget.setPointerCapture(e.pointerId);
  };

  /** Moves the node once the pointer has passed the drag threshold. */
  const handlePointerMove = (e: ReactPointerEvent<SVGGElement>) => {
    const drag = dragStateRef.current;
    if (!drag) return;
    if (!drag.moved && Math.hypot(e.clientX - drag.startClientX, e.clientY - drag.startClientY) < DRAG_THRESHOLD_PX) return;
    if (!drag.moved) {
      drag.moved = true;
      onDragStart(id);
    }
    const current = clientToSvgPoint(drag.svg, e.clientX, e.clientY);
    if (!current) return;
    onPositionChange(id, { x: drag.startPosition.x + (current.x - drag.startSvgX), y: drag.startPosition.y + (current.y - drag.startSvgY) });
  };

  /** Ends the drag; a press that never moved stays a click. */
  const handlePointerUp = (e: ReactPointerEvent<SVGGElement>) => {
    const drag = dragStateRef.current;
    dragStateRef.current = null;
    if (drag?.moved) {
      suppressNextClickRef.current = true;
      onDragEnd();
    }
    if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
  };

  return (
    <g
      role="button"
      tabIndex={0}
      aria-label={ariaLabel}
      aria-pressed={selected}
      data-node-id={id}
      data-testid={`node-${id}`}
      {...attributes}
      onClick={(e) => handleActivate(e.shiftKey || e.ctrlKey || e.metaKey)}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          handleActivate(e.shiftKey || e.ctrlKey || e.metaKey);
        }
      }}
      onPointerDown={readOnly ? undefined : handlePointerDown}
      onPointerMove={readOnly ? undefined : handlePointerMove}
      onPointerUp={readOnly ? undefined : handlePointerUp}
      onPointerCancel={readOnly ? undefined : handlePointerUp}
      onPointerEnter={() => setHovered(true)}
      onPointerLeave={() => setHovered(false)}
      onFocus={() => setFocused(true)}
      onBlur={() => setFocused(false)}
      className={className}
      style={{ cursor: 'pointer', outline: 'none' }}
      transform={`translate(${position.x}, ${position.y})`}
    >
      {renderContent({ id, position, shape, direction, selected, connectTarget, readOnly, hovered, focused, port, width: NODE_WIDTH, height: NODE_HEIGHT })}

      {!readOnly && (
        <g
          aria-hidden="true"
          data-testid={`node-port-${id}`}
          transform={`translate(${port.x}, ${port.y})`}
          style={{ cursor: 'crosshair', opacity: hovered ? 1 : 0, transition: 'opacity 150ms' }}
          onPointerDown={(e) => {
            if (e.pointerType === 'mouse' && e.button !== 0) return;
            e.stopPropagation();
            e.preventDefault();
            onConnectStart(id, e);
          }}
          onClick={(e) => e.stopPropagation()}
        >
          <title>Drag to another node to connect</title>
          <circle r={10} fill="transparent" />
          <circle r={5.5} fill="var(--flow-surface, #ffffff)" stroke="var(--flow-accent, #2563eb)" strokeWidth={2} />
        </g>
      )}
    </g>
  );
}
