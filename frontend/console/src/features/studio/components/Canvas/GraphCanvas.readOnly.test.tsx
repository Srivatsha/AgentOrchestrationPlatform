/**
 * File: GraphCanvas.readOnly.test.tsx
 * Proves GraphCanvas's optional `readOnly` and run-overlay props (build-run-visualizer): read-only drops every
 * editing affordance but keeps selection; every overlay state draws its own badge; edges carry taken or untaken;
 * and the same canvas WITHOUT those props still shows the editing affordances (Studio is unchanged).
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { GraphCanvas, type GraphCanvasProps } from './GraphCanvas';
import { computeLayout } from './layout';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { RUN_OVERLAY_LABEL, RUN_OVERLAY_ORDER, type RunNodeOverlay } from '../../domain/runs/runOverlay';
import { VIZ_GRAPH } from '@/shared/test/runFixtures';

const registry = buildNodeTypeRegistry([]);

/** Renders the canvas with spies for every callback; returns the spies. */
function renderCanvas(over: Partial<GraphCanvasProps> = {}) {
  const spies = {
    onSelectNode: vi.fn(),
    onClearSelection: vi.fn(),
    onMoveNodes: vi.fn(),
    onConnectNodes: vi.fn(),
    onAddNextNode: vi.fn(),
  };
  render(
    <GraphCanvas
      graph={VIZ_GRAPH}
      nodeTypes={registry}
      positions={computeLayout(VIZ_GRAPH)}
      selectedNodeIds={new Set()}
      selectedEdgeId={null}
      nodeIdsWithBlockingIssues={new Set()}
      onSelectNode={spies.onSelectNode}
      onSelectEdge={() => undefined}
      onSetNodeSelection={() => undefined}
      onClearSelection={spies.onClearSelection}
      onAddNextNode={spies.onAddNextNode}
      onConnectNodes={spies.onConnectNodes}
      onReconnectEdge={() => undefined}
      onMoveNodes={spies.onMoveNodes}
      direction="horizontal"
      zoom={1}
      {...over}
    />,
  );
  return spies;
}

describe('GraphCanvas read-only mode', () => {
  it('keeps the editing affordances when the prop is absent (Studio unchanged)', () => {
    renderCanvas();
    expect(screen.getByTestId('node-port-intake')).toBeInTheDocument();
    expect(screen.getByTestId('node-add-next-intake')).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'Workflow graph canvas' })).toBeInTheDocument();
  });

  it('removes the connection port, the add-next button and the marquee target handlers', () => {
    renderCanvas({ readOnly: true });
    expect(screen.queryByTestId('node-port-intake')).toBeNull();
    expect(screen.queryByTestId('node-add-next-intake')).toBeNull();
    expect(screen.getByRole('img', { name: 'Run graph canvas (read-only)' })).toBeInTheDocument();
  });

  it('selects a node by click and by Enter, but a drag never moves it', () => {
    const { onSelectNode, onMoveNodes } = renderCanvas({ readOnly: true });
    const node = screen.getByTestId('node-intake');
    fireEvent.click(node);
    expect(onSelectNode).toHaveBeenCalledWith('intake', false);
    fireEvent.keyDown(node, { key: 'Enter' });
    expect(onSelectNode).toHaveBeenCalledTimes(2);
    fireEvent.pointerDown(node, { clientX: 0, clientY: 0, button: 0, pointerType: 'mouse', pointerId: 1 });
    fireEvent.pointerMove(node, { clientX: 80, clientY: 40, pointerType: 'mouse', pointerId: 1 });
    fireEvent.pointerUp(node, { clientX: 80, clientY: 40, pointerType: 'mouse', pointerId: 1 });
    expect(onMoveNodes).not.toHaveBeenCalled();
  });

  it('clears the selection on a click of the empty background, with no marquee', () => {
    const { onClearSelection } = renderCanvas({ readOnly: true });
    fireEvent.click(screen.getByTestId('canvas-background'));
    expect(onClearSelection).toHaveBeenCalled();
    fireEvent.pointerDown(screen.getByTestId('canvas-background'), { clientX: 0, clientY: 0, button: 0, pointerType: 'mouse', pointerId: 1 });
    fireEvent.pointerMove(screen.getByTestId('canvas-background'), { clientX: 90, clientY: 90, pointerType: 'mouse', pointerId: 1 });
    expect(screen.queryByTestId('marquee')).toBeNull();
  });

  it('draws a real loop-back edge for the cycle even in read-only mode', () => {
    renderCanvas({ readOnly: true });
    expect(screen.getByTestId('edge-e-fix-check').getAttribute('aria-label')).toContain('loop-back retry edge');
  });
});

describe('GraphCanvas run overlay', () => {
  it('draws one badge per overlay state, each with its own label and its own ring pattern', () => {
    const states: RunNodeOverlay[] = ['done', 'running', 'waiting-approval', 'failed', 'cancelled'];
    const overlay = new Map<string, RunNodeOverlay>(VIZ_GRAPH.nodes.map((n, i) => [n.nodeId, states[i]]));
    renderCanvas({ readOnly: true, runOverlay: overlay });
    VIZ_GRAPH.nodes.forEach((n, i) => {
      const badge = screen.getByTestId(`node-run-${n.nodeId}`);
      expect(badge).toHaveAttribute('data-run-visual', states[i]);
      expect(badge.querySelector('title')?.textContent).toBe(RUN_OVERLAY_LABEL[states[i]]);
      expect(screen.getByTestId(`node-${n.nodeId}`).getAttribute('aria-label')).toContain(`run status: ${RUN_OVERLAY_LABEL[states[i]]}`);
    });
    expect(screen.getByText('Waiting for approval', { selector: 'text' })).toBeInTheDocument();
  });

  it('gives every one of the eight states a distinct glyph, so none relies on colour alone', () => {
    const seen = new Set<string>();
    for (const state of RUN_OVERLAY_ORDER) {
      const overlay = new Map<string, RunNodeOverlay>([['intake', state]]);
      const { unmount } = render(
        <GraphCanvas
          graph={VIZ_GRAPH}
          nodeTypes={registry}
          positions={computeLayout(VIZ_GRAPH)}
          selectedNodeIds={new Set()}
          selectedEdgeId={null}
          nodeIdsWithBlockingIssues={new Set()}
          onSelectNode={() => undefined}
          onSelectEdge={() => undefined}
          onSetNodeSelection={() => undefined}
          onClearSelection={() => undefined}
          onAddNextNode={() => undefined}
          onConnectNodes={() => undefined}
          onReconnectEdge={() => undefined}
          onMoveNodes={() => undefined}
          direction="horizontal"
          zoom={1}
          readOnly
          runOverlay={overlay}
        />,
      );
      const group = screen.getByTestId('node-run-intake');
      const glyph = group.querySelectorAll('path')[0]?.getAttribute('d') ?? '';
      const dash = group.querySelector('rect')?.getAttribute('stroke-dasharray') ?? 'solid';
      seen.add(`${glyph}|${dash}`);
      unmount();
    }
    expect(seen.size).toBe(RUN_OVERLAY_ORDER.length);
  });

  it('marks edges taken or untaken, and leaves them unmarked without the prop', () => {
    renderCanvas({ readOnly: true, runOverlay: new Map(), takenEdgeIds: new Set(['e-intake-check']) });
    expect(screen.getByTestId('edge-e-intake-check')).toHaveAttribute('data-run-edge', 'taken');
    expect(screen.getByTestId('edge-e-check-fix')).toHaveAttribute('data-run-edge', 'untaken');
  });

  it('leaves edges without a run mark when no taken set is passed', () => {
    renderCanvas({ readOnly: true });
    expect(screen.getByTestId('edge-e-intake-check')).not.toHaveAttribute('data-run-edge');
  });
});
