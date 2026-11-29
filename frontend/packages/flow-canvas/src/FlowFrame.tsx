// File: FlowFrame.tsx
// Draws one frame behind a set of nodes: a rounded, tinted rectangle with a header (title, optional chips and
// subtitle, an optional progress line, an optional slot), an empty-area hint, a collapse toggle, and, when the
// frame is collapsed, just a one-line tag above its owner box. The package does not know what a frame means;
// the host describes it (frames.ts) and gets back clicks on the header and the toggle.
//
// Pointer rules: the tinted area never takes pointer events (a press on it falls through to the empty-canvas
// target, a node or an edge beneath or above it), so the frame cannot steal a drag, a port or a line. Only the
// header band and the toggle take the pointer. The toggle is a real keyboard stop (Enter or Space) with an
// aria-label; the header click is a pointer shortcut for selecting the owner node, which is itself focusable.
// Header rows (2026-11-29, run page loop frame fix): title and subtitle share the top 40 units, the progress text and bar sit on
// their own row below them, and the band is the same height with or without progress (frames.ts), so Studio and the run page agree.
// Colours come only from design-token variables named --color-flow-frame-<variant>-fill|border|ink.

import type { KeyboardEvent, MouseEvent } from 'react';
import { FRAME_COLLAPSED_TAG_HEIGHT, FRAME_HEADER_TEXT_HEIGHT, frameHeaderHeight, type FlowFrameData } from './frames';
import type { Rect } from './types';

/** Width of the toggle's hit box. */
const TOGGLE_SIZE = 22;
/** Height of the progress bar track. */
const BAR_HEIGHT = 4;

/** Props for {@link FlowFrame}. */
export interface FlowFrameProps {
  readonly frame: FlowFrameData;
  /** Where the frame sits, from `computeFrameBounds`. */
  readonly bounds: Rect;
  /**
   * Which half to draw. 'area' is the tinted rectangle (drawn under the lines); 'header' is the header band, toggle, progress line and empty hint
   * (drawn over the lines, under the nodes, so no line strikes through the words); 'all' (default) draws both, area first.
   */
  readonly part?: 'all' | 'area' | 'header';
  /** The header (or collapsed tag) was clicked: select the owner node. `additive` is true for Shift, Ctrl or Cmd. */
  readonly onSelectOwner?: (ownerNodeId: string, additive: boolean) => void;
  /** The toggle was used. Absent hides the toggle. */
  readonly onToggleCollapsed?: (frameId: string) => void;
}

/** The three token colours of a frame variant, as CSS values. */
function colorsOf(variant: FlowFrameData['variant']): { fill: string; border: string; ink: string } {
  return {
    fill: `var(--color-flow-frame-${variant}-fill)`,
    border: `var(--color-flow-frame-${variant}-border)`,
    ink: `var(--color-flow-frame-${variant}-ink)`,
  };
}

/**
 * Renders the frame.
 * @param props See {@link FlowFrameProps}.
 * @returns An SVG group: the area and header, or the collapsed tag.
 * @remarks
 * Steps:
 * 1. Expanded: draw the tinted rectangle (no pointer events), then the header band as an HTML block inside a foreignObject (title and chips on one line, the subtitle ellipsised under it), the progress line when there is one (a progressbar with aria values), and the empty hint when the frame has no members.
 * 2. Collapsed: draw only a one-line tag above the owner box with the title and the toggle; the owner box itself is the host's node.
 * 3. The header band takes clicks (select the owner); the toggle takes click, Enter and Space and stops them reaching the header.
 */
export function FlowFrame({ frame, bounds, part = 'all', onSelectOwner, onToggleCollapsed }: FlowFrameProps) {
  const { fill, border, ink } = colorsOf(frame.variant);
  const name = frame.ariaLabel ?? frame.header.title;
  const headerHeight = frameHeaderHeight(frame);
  const collapsed = frame.collapsed;

  /** Selects the owner node from a header click. */
  const handleHeaderClick = (e: MouseEvent) => {
    onSelectOwner?.(frame.ownerNodeId, e.shiftKey || e.ctrlKey || e.metaKey);
  };
  /** Toggles collapse and keeps the click from also selecting the owner. */
  const handleToggleClick = (e: MouseEvent) => {
    e.stopPropagation();
    onToggleCollapsed?.(frame.id);
  };
  /** Toggles collapse from Enter or Space. */
  const handleToggleKey = (e: KeyboardEvent) => {
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      e.stopPropagation();
      onToggleCollapsed?.(frame.id);
    }
  };

  /** The toggle button, drawn at (x, y) in canvas units. */
  const toggle = (x: number, y: number) =>
    onToggleCollapsed ? (
      <g
        role="button"
        tabIndex={0}
        aria-label={collapsed ? `Expand ${name}` : `Collapse ${name}`}
        aria-expanded={!collapsed}
        data-testid={`flow-frame-toggle-${frame.id}`}
        style={{ cursor: 'pointer', outlineOffset: 2 }}
        pointerEvents="all"
        onClick={handleToggleClick}
        onKeyDown={handleToggleKey}
        onPointerDown={(e) => e.stopPropagation()}
      >
        <rect x={x} y={y} width={TOGGLE_SIZE} height={TOGGLE_SIZE} rx={5} fill="var(--color-surface)" stroke={border} strokeWidth={1} />
        <path d={collapsed ? `M ${x + 6} ${y + 11} H ${x + 16} M ${x + 11} ${y + 6} V ${y + 16}` : `M ${x + 6} ${y + 11} H ${x + 16}`} stroke={ink} strokeWidth={1.75} strokeLinecap="round" fill="none" />
      </g>
    ) : null;

  const drawArea = part !== 'header';
  const drawHeader = part !== 'area';

  if (collapsed) {
    const tagWidth = Math.max(bounds.width * 0.7, 120);
    const tagY = bounds.y - FRAME_COLLAPSED_TAG_HEIGHT - 4;
    return (
      <>
        {drawArea && <g data-testid={`flow-frame-${frame.id}`} data-variant={frame.variant} data-collapsed="true" role="group" aria-label={`${name} (collapsed)`} pointerEvents="none" />}
        {drawHeader && (
      <g data-variant={frame.variant} pointerEvents="none">
        <foreignObject x={bounds.x} y={tagY} width={tagWidth} height={FRAME_COLLAPSED_TAG_HEIGHT}>
          <div
            style={{ height: '100%', display: 'flex', alignItems: 'center', gap: 6, padding: '0 8px', borderRadius: 6, border: `1px solid ${border}`, background: fill, color: ink, fontSize: 11, fontWeight: 600, overflow: 'hidden', whiteSpace: 'nowrap', textOverflow: 'ellipsis', boxSizing: 'border-box', cursor: 'pointer', pointerEvents: 'auto' }}
            onClick={handleHeaderClick}
          >
            {frame.header.title}
          </div>
        </foreignObject>
        {toggle(bounds.x + tagWidth + 4, tagY)}
      </g>
        )}
      </>
    );
  }

  const progress = frame.progress;
  const barWidth = Math.max(0, bounds.width - 2 * 12 - TOGGLE_SIZE - 8);
  const ratio = progress ? (progress.max && progress.max > 0 ? Math.min(1, progress.value / progress.max) : progress.value > 0 ? 1 : 0) : 0;
  // The text sits on the frame's own fill, so a line that runs through the header (a For Each's line into its body, in a vertical flow) disappears behind the words instead of striking through them.
  const knockout = { background: fill, borderRadius: 3, padding: '0 3px', marginLeft: -3 } as const;
  return (
    <>
      {drawArea && (
        <g data-testid={`flow-frame-${frame.id}`} data-variant={frame.variant} data-collapsed="false" role="group" aria-label={name} pointerEvents="none">
          <rect x={bounds.x} y={bounds.y} width={bounds.width} height={bounds.height} rx={14} ry={14} fill={fill} stroke={border} strokeWidth={1.5} data-testid={`flow-frame-area-${frame.id}`} />
        </g>
      )}
      {drawHeader && (
    <g data-variant={frame.variant} pointerEvents="none" data-testid={part === 'header' ? `flow-frame-head-${frame.id}` : undefined}>
      <foreignObject x={bounds.x + 12} y={bounds.y + 6} width={Math.max(0, bounds.width - 24 - TOGGLE_SIZE - 8)} height={FRAME_HEADER_TEXT_HEIGHT}>
        <div
          data-testid={`flow-frame-header-${frame.id}`}
          style={{ color: ink, cursor: 'pointer', pointerEvents: 'auto', overflow: 'hidden', fontSize: 12, lineHeight: '16px' }}
          onClick={handleHeaderClick}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: 6, whiteSpace: 'nowrap' }}>
            <span style={{ fontWeight: 700, overflow: 'hidden', textOverflow: 'ellipsis', ...knockout }}>{frame.header.title}</span>
            {frame.header.chips?.map((chip) => (
              <span key={chip} style={{ border: `1px solid ${border}`, borderRadius: 999, padding: '0 6px', fontSize: 10, fontFamily: 'monospace', background: 'var(--color-surface)' }}>
                {chip}
              </span>
            ))}
            {frame.headerSlot}
          </div>
          {frame.header.subtitle && (
            <div style={{ fontSize: 11, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={frame.header.subtitle}>
              <span style={knockout}>{frame.header.subtitle}</span>
            </div>
          )}
        </div>
      </foreignObject>
      {toggle(bounds.x + bounds.width - TOGGLE_SIZE - 10, bounds.y + 8)}
      {progress && (
        <g data-testid={`flow-frame-progress-${frame.id}`} pointerEvents="none">
          <rect x={bounds.x + 9} y={bounds.y + headerHeight - 20} width={Math.min(barWidth + 6, progress.text.length * 6 + 8)} height={13} rx={3} fill={fill} />
          <text x={bounds.x + 12} y={bounds.y + headerHeight - 10} fontSize={11} fill={ink} data-testid={`flow-frame-progress-text-${frame.id}`}>
            {progress.text}
          </text>
          <g
            role="progressbar"
            aria-label={progress.text}
            aria-valuemin={0}
            aria-valuenow={progress.value}
            aria-valuemax={progress.max ?? undefined}
            aria-valuetext={progress.text}
          >
            <rect x={bounds.x + 12} y={bounds.y + headerHeight - 6} width={barWidth} height={BAR_HEIGHT} rx={2} fill="var(--color-surface)" stroke={border} strokeWidth={0.5} />
            <rect x={bounds.x + 12} y={bounds.y + headerHeight - 6} width={barWidth * ratio} height={BAR_HEIGHT} rx={2} fill={ink} />
          </g>
        </g>
      )}
      {frame.memberNodeIds.length === 0 && frame.emptyHint && (
        <text x={bounds.x + bounds.width / 2} y={bounds.y + headerHeight + (bounds.height - headerHeight) / 2 + 4} textAnchor="middle" fontSize={12} fill={ink} fontStyle="italic" data-testid={`flow-frame-empty-${frame.id}`}>
          {frame.emptyHint}
        </text>
      )}
    </g>
      )}
    </>
  );
}
