// File: FlowCanvas.test.tsx
// Proves the canvas end to end with a toy host: right-angle edges leave the node sides, the arrowhead is
// drawn, a loop-closing edge runs below the flow, the dot grid appears only when asked, read-only drops
// the editing affordances, run state marks edges, and the host's edge style (label, colour, dash) is used.

import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { FlowCanvas, type FlowCanvasProps } from './FlowCanvas';
import { NODE_HEIGHT, NODE_WIDTH } from './types';

const nodes: FlowCanvasProps['nodes'] = [
  { id: 'a', position: { x: 40, y: 40 }, shape: 'rect', ariaLabel: 'A' },
  { id: 'b', position: { x: 280, y: 150 }, shape: 'rect', ariaLabel: 'B' },
  { id: 'c', position: { x: 520, y: 40 }, shape: 'rect', ariaLabel: 'C' },
];

/** Renders the canvas with spies and neutral defaults, overridable per test. */
function renderCanvas(over: Partial<FlowCanvasProps> = {}) {
  const onSelectNode = vi.fn();
  render(
    <FlowCanvas
      nodes={nodes}
      edges={[
        { id: 'a-b', from: 'a', to: 'b' },
        { id: 'b-c', from: 'b', to: 'c' },
        { id: 'c-a', from: 'c', to: 'a', loop: true },
      ]}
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
      ariaLabel="Test canvas"
      {...over}
    />,
  );
  return { onSelectNode };
}

describe('FlowCanvas', () => {
  it('draws a right-angle path with an arrowhead for every edge, leaving the node side', () => {
    renderCanvas();
    const d = screen.getByTestId('edge-path-a-b').getAttribute('d') ?? '';
    expect(d.startsWith(`M ${40 + NODE_WIDTH} ${40 + NODE_HEIGHT / 2}`)).toBe(true);
    expect(d).toContain('Q');
    expect(d).not.toContain('C ');
    expect(screen.getByTestId('edge-arrow-a-b').getAttribute('points')).toBeTruthy();
  });

  it('routes the loop-closing edge below both nodes', () => {
    renderCanvas();
    const d = screen.getByTestId('edge-path-c-a').getAttribute('d') ?? '';
    const ys = [...d.matchAll(/(?:L|Q|M) [\d.]+ ([\d.]+)/g)].map((m) => Number(m[1]));
    expect(Math.max(...ys)).toBeGreaterThan(40 + NODE_HEIGHT);
  });

  it('uses the host edge style: label, colour and dash', () => {
    renderCanvas({ edgeStyle: (edge) => (edge.id === 'a-b' ? { label: 'Yes', color: 'rgb(1, 2, 3)', dashed: true, ariaLabel: 'a to b' } : {}) });
    expect(screen.getByTestId('edge-label-a-b').textContent).toBe('Yes');
    const path = screen.getByTestId('edge-path-a-b');
    expect(path.getAttribute('stroke')).toBe('rgb(1, 2, 3)');
    expect(path.getAttribute('stroke-dasharray')).toBeTruthy();
    expect(screen.getByTestId('edge-a-b').getAttribute('aria-label')).toBe('a to b');
  });

  it('marks run state: untaken edges are thin and dashed, taken edges thick', () => {
    renderCanvas({
      edges: [
        { id: 'a-b', from: 'a', to: 'b', runState: 'taken' },
        { id: 'b-c', from: 'b', to: 'c', runState: 'untaken' },
      ],
    });
    expect(screen.getByTestId('edge-path-a-b').getAttribute('stroke-width')).toBe('3');
    expect(screen.getByTestId('edge-path-b-c').getAttribute('stroke-dasharray')).toBe('5 4');
    expect(screen.getByTestId('edge-a-b')).toHaveAttribute('data-run-edge', 'taken');
  });

  it('leaves the dot grid out by default', () => {
    renderCanvas();
    expect(screen.queryByTestId('flow-dot-grid')).toBeNull();
  });

  it('shows the dot grid when showDots is on', () => {
    renderCanvas({ showDots: true });
    expect(screen.getByTestId('flow-dot-grid')).toBeInTheDocument();
  });

  it('read-only has no connection ports; editing shows them', () => {
    renderCanvas({ readOnly: true });
    expect(screen.queryByTestId('node-port-a')).toBeNull();
  });

  it('shows a connection port on each node when editable', () => {
    renderCanvas();
    expect(screen.getByTestId('node-port-a')).toBeInTheDocument();
  });

  it('selects a node by click and by Enter', () => {
    const { onSelectNode } = renderCanvas();
    fireEvent.click(screen.getByTestId('node-a'));
    expect(onSelectNode).toHaveBeenCalledWith('a', false);
    fireEvent.keyDown(screen.getByTestId('node-b'), { key: 'Enter' });
    expect(onSelectNode).toHaveBeenCalledWith('b', false);
  });
});
