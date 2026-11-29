// File: FlowFrame.test.tsx
// Proves the frame component: header, chips and subtitle render, the progress line is a real progressbar, a `zone`
// frame renders its header slot, the toggle is a keyboard stop with a name, the header selects the owner, a collapsed frame
// leaves only a tag, and the frame never takes pointer events outside its header and toggle. Also proves the canvas draws
// frames behind nodes, leaves node clicks alone, and hides members when collapsed.

import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { FlowCanvas, type FlowCanvasProps } from './FlowCanvas';
import { FlowFrame } from './FlowFrame';
import type { FlowFrameData } from './frames';

const bounds = { x: 100, y: 20, width: 320, height: 140 };

/** Builds a frame with defaults. */
function frameData(over: Partial<FlowFrameData> = {}): FlowFrameData {
  return {
    id: 'f1',
    variant: 'loop',
    ownerNodeId: 'loop',
    memberNodeIds: ['a'],
    collapsed: false,
    header: { title: 'For each row', subtitle: 'rows from Read attachment, up to 500, one at a time', chips: ['{{item}}'] },
    ...over,
  };
}

/** Renders one frame inside an svg. */
function renderFrame(data: FlowFrameData, handlers: { onSelectOwner?: (id: string, additive: boolean) => void; onToggleCollapsed?: (id: string) => void } = {}) {
  return render(
    <svg>
      <FlowFrame frame={data} bounds={bounds} {...handlers} />
    </svg>,
  );
}

describe('FlowFrame', () => {
  it('renders the header title, subtitle and chip, with an accessible name', () => {
    renderFrame(frameData());
    const group = screen.getByRole('group', { name: 'For each row' });
    expect(group).toHaveAttribute('data-variant', 'loop');
    expect(screen.getByText('For each row')).toBeInTheDocument();
    expect(screen.getByText('{{item}}')).toBeInTheDocument();
    expect(screen.getByText(/rows from Read attachment/)).toBeInTheDocument();
  });

  it('draws the area from the variant tokens and never takes pointer events on the area', () => {
    renderFrame(frameData());
    const area = screen.getByTestId('flow-frame-area-f1');
    expect(area.getAttribute('fill')).toBe('var(--color-flow-frame-loop-fill)');
    expect(area.getAttribute('stroke')).toBe('var(--color-flow-frame-loop-border)');
    expect(screen.getByTestId('flow-frame-f1')).toHaveAttribute('pointer-events', 'none');
  });

  it('shows the progress sentence and a progressbar with aria values', () => {
    renderFrame(frameData({ progress: { value: 5, max: 8, text: 'Row 6 of 8, 5 done, 0 failed' } }));
    const bar = screen.getByRole('progressbar');
    expect(bar).toHaveAttribute('aria-valuenow', '5');
    expect(bar).toHaveAttribute('aria-valuemax', '8');
    expect(bar).toHaveAttribute('aria-valuemin', '0');
    expect(screen.getByTestId('flow-frame-progress-text-f1').textContent).toBe('Row 6 of 8, 5 done, 0 failed');
  });

  it('omits the aria maximum while the total is unknown', () => {
    renderFrame(frameData({ progress: { value: 2, max: null, text: 'Row 3, 2 done, 0 failed' } }));
    expect(screen.getByRole('progressbar')).not.toHaveAttribute('aria-valuemax');
  });

  it('renders a zone frame with the zone tokens and a header slot for rules', () => {
    renderFrame(frameData({ variant: 'zone', header: { title: 'Autonomy zone' }, headerSlot: <span data-testid="rules-slot">3 rules</span> }));
    expect(screen.getByTestId('flow-frame-area-f1').getAttribute('fill')).toBe('var(--color-flow-frame-zone-fill)');
    expect(screen.getByTestId('rules-slot').textContent).toBe('3 rules');
  });

  it('shows the empty hint only when there are no members', () => {
    renderFrame(frameData({ memberNodeIds: [], emptyHint: 'Drop steps here' }));
    expect(screen.getByTestId('flow-frame-empty-f1').textContent).toBe('Drop steps here');
  });

  it('selects the owner when the header is clicked, with the additive flag for a modifier click', () => {
    const onSelectOwner = vi.fn();
    renderFrame(frameData(), { onSelectOwner });
    fireEvent.click(screen.getByTestId('flow-frame-header-f1'));
    expect(onSelectOwner).toHaveBeenCalledWith('loop', false);
    fireEvent.click(screen.getByTestId('flow-frame-header-f1'), { shiftKey: true });
    expect(onSelectOwner).toHaveBeenLastCalledWith('loop', true);
  });

  it('has a collapse toggle that is a named keyboard stop (Enter and Space) and does not also select the owner', () => {
    const onToggleCollapsed = vi.fn();
    const onSelectOwner = vi.fn();
    renderFrame(frameData(), { onToggleCollapsed, onSelectOwner });
    const toggle = screen.getByRole('button', { name: 'Collapse For each row' });
    expect(toggle).toHaveAttribute('tabindex', '0');
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    fireEvent.keyDown(toggle, { key: 'Enter' });
    fireEvent.keyDown(toggle, { key: ' ' });
    fireEvent.click(toggle);
    expect(onToggleCollapsed).toHaveBeenCalledTimes(3);
    expect(onToggleCollapsed).toHaveBeenCalledWith('f1');
    expect(onSelectOwner).not.toHaveBeenCalled();
  });

  it('hides the toggle when the host gives no handler', () => {
    renderFrame(frameData());
    expect(screen.queryByTestId('flow-frame-toggle-f1')).toBeNull();
  });

  it('draws only a tag with an Expand toggle when collapsed', () => {
    renderFrame(frameData({ collapsed: true }), { onToggleCollapsed: () => undefined });
    expect(screen.getByTestId('flow-frame-f1')).toHaveAttribute('data-collapsed', 'true');
    expect(screen.queryByTestId('flow-frame-area-f1')).toBeNull();
    expect(screen.getByRole('button', { name: 'Expand For each row' })).toHaveAttribute('aria-expanded', 'false');
  });
});

describe('FlowCanvas with frames', () => {
  const nodes: FlowCanvasProps['nodes'] = [
    { id: 'loop', position: { x: 40, y: 80 }, shape: 'rect', ariaLabel: 'Loop' },
    { id: 'a', position: { x: 300, y: 80 }, shape: 'rect', ariaLabel: 'A' },
    { id: 'b', position: { x: 540, y: 80 }, shape: 'rect', ariaLabel: 'B' },
  ];
  const edges: FlowCanvasProps['edges'] = [
    { id: 'in', from: 'loop', to: 'a' },
    { id: 'ab', from: 'a', to: 'b' },
    { id: 'back', from: 'b', to: 'loop', loop: true },
  ];

  /** Renders the canvas with one frame around a and b. */
  function renderCanvas(frame: FlowFrameData, over: Partial<FlowCanvasProps> = {}) {
    const onSelectNode = vi.fn();
    const onSelectFrameOwner = vi.fn();
    const onToggleFrame = vi.fn();
    render(
      <FlowCanvas
        nodes={nodes}
        edges={edges}
        frames={[frame]}
        direction="horizontal"
        zoom={1}
        selectedNodeIds={new Set()}
        selectedEdgeId={null}
        renderNode={({ width, height }) => <rect width={width} height={height} />}
        edgeStyle={() => ({})}
        onSelectNode={onSelectNode}
        onSelectEdge={() => undefined}
        onSetNodeSelection={() => undefined}
        onClearSelection={() => undefined}
        onConnect={() => undefined}
        onReconnect={() => undefined}
        onMoveNodes={() => undefined}
        onSelectFrameOwner={onSelectFrameOwner}
        onToggleFrame={onToggleFrame}
        ariaLabel="Canvas"
        {...over}
      />,
    );
    return { onSelectNode, onSelectFrameOwner, onToggleFrame };
  }

  it('draws the frame behind the edges and nodes', () => {
    renderCanvas(frameData({ memberNodeIds: ['a', 'b'] }));
    const svg = screen.getByTestId('flow-canvas');
    const order = Array.from(svg.querySelectorAll('[data-testid]')).map((el) => el.getAttribute('data-testid'));
    const frameAt = order.indexOf('flow-frame-f1');
    expect(frameAt).toBeGreaterThan(order.indexOf('canvas-background'));
    expect(frameAt).toBeLessThan(order.indexOf('edge-in'));
    expect(frameAt).toBeLessThan(order.indexOf('node-a'));
  });

  it('draws the frame header above the lines and below the nodes, so no line strikes through the title', () => {
    renderCanvas(frameData({ memberNodeIds: ['a', 'b'] }));
    const order = Array.from(screen.getByTestId('flow-canvas').querySelectorAll('[data-testid]')).map((el) => el.getAttribute('data-testid'));
    const headAt = order.indexOf('flow-frame-head-f1');
    expect(headAt).toBeGreaterThan(order.indexOf('edge-in'));
    expect(headAt).toBeGreaterThan(order.indexOf('edge-back'));
    expect(headAt).toBeLessThan(order.indexOf('node-a'));
  });

  it('does not block a click on a node that sits inside the frame', () => {
    const { onSelectNode, onSelectFrameOwner } = renderCanvas(frameData({ memberNodeIds: ['a', 'b'] }));
    fireEvent.click(screen.getByTestId('node-a'));
    expect(onSelectNode).toHaveBeenCalledWith('a', false);
    expect(onSelectFrameOwner).not.toHaveBeenCalled();
    expect(screen.getByTestId('node-port-a')).toBeInTheDocument();
  });

  it('selects the owner node from the frame header', () => {
    const { onSelectFrameOwner } = renderCanvas(frameData({ memberNodeIds: ['a', 'b'] }));
    fireEvent.click(screen.getByTestId('flow-frame-header-f1'));
    expect(onSelectFrameOwner).toHaveBeenCalledWith('loop', false);
  });

  it('hides the member nodes and their lines when the frame is collapsed, keeping the owner box', () => {
    renderCanvas(frameData({ memberNodeIds: ['a', 'b'], collapsed: true }));
    expect(screen.queryByTestId('node-a')).toBeNull();
    expect(screen.queryByTestId('node-b')).toBeNull();
    expect(screen.getByTestId('node-loop')).toBeInTheDocument();
    expect(screen.queryByTestId('edge-in')).toBeNull();
    expect(screen.queryByTestId('edge-back')).toBeNull();
  });

  it('toggles collapse from the keyboard through the host callback', () => {
    const { onToggleFrame } = renderCanvas(frameData({ memberNodeIds: ['a', 'b'] }));
    fireEvent.keyDown(screen.getByRole('button', { name: 'Collapse For each row' }), { key: 'Enter' });
    expect(onToggleFrame).toHaveBeenCalledWith('f1');
  });
});
