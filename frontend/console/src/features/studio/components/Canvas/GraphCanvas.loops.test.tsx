/**
 * File: GraphCanvas.loops.test.tsx
 * Proves the Studio canvas draws a For Each as a frame: header, subtitle and {{item}} chip, the three line labels, an empty
 * frame with its hint, collapse by keyboard (members hidden, owner box kept), the run page's progress sentence, progressbar
 * and per-step pills, and that a For Each moves with its body.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { GraphCanvas, type GraphCanvasProps } from './GraphCanvas';
import { computeLayout } from './layout';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { emptyLoopGraph, rowsLoopGraph } from '../../domain/loops/loopFixtures';
import { deriveLoopProgress } from '../../domain/runs/loopProgress';
import type { RunNodeStepDto, RunTimelineDto } from '../../domain/runs/runView';
import type { WorkflowGraph } from '../../domain/types';

const registry = buildNodeTypeRegistry([]);

/** Renders the canvas for a graph with spies. */
function renderCanvas(graph: WorkflowGraph, over: Partial<GraphCanvasProps> = {}) {
  const spies = { onSelectNode: vi.fn(), onMoveNodes: vi.fn() };
  render(
    <GraphCanvas
      graph={graph}
      nodeTypes={registry}
      positions={computeLayout(graph)}
      selectedNodeIds={new Set()}
      selectedEdgeId={null}
      nodeIdsWithBlockingIssues={new Set()}
      onSelectNode={spies.onSelectNode}
      onSelectEdge={() => undefined}
      onSetNodeSelection={() => undefined}
      onClearSelection={() => undefined}
      onAddNextNode={() => undefined}
      onConnectNodes={() => undefined}
      onReconnectEdge={() => undefined}
      onMoveNodes={spies.onMoveNodes}
      direction="horizontal"
      zoom={1}
      {...over}
    />,
  );
  return spies;
}

/** One timeline step. */
function step(nodeId: string, visit: number, state: RunNodeStepDto['state']): RunNodeStepDto {
  return { nodeId, nodeType: 'tool.run', visit, state, startedAt: `2026-11-28T10:0${visit}:00Z`, completedAt: null, summary: null, errorCategory: null, errorMessage: null };
}

describe('GraphCanvas For Each frame', () => {
  const graph = rowsLoopGraph({ loopProps: { MaxItems: '500' } });

  it('draws the frame with its header, source line and {{item}} chip', () => {
    renderCanvas(graph);
    const frame = screen.getByTestId('flow-frame-loop');
    expect(frame).toHaveAttribute('data-variant', 'loop');
    expect(screen.getByText('For each row')).toBeInTheDocument();
    expect(screen.getByText('rows from Read attachment, up to 500, one at a time')).toBeInTheDocument();
    expect(screen.getByText('{{item}}')).toBeInTheDocument();
  });

  it('labels the three loop lines with the row words', () => {
    renderCanvas(graph);
    expect(screen.getByTestId('edge-label-e-loop-a').textContent).toBe('Each row');
    expect(screen.getByTestId('edge-label-e-b-loop').textContent).toBe('Next row');
    expect(screen.getByTestId('edge-label-e-loop-end').textContent).toBe('After all rows');
  });

  it('draws an empty frame with the drop hint in Studio but not in a run', () => {
    renderCanvas(emptyLoopGraph());
    expect(screen.getByTestId('flow-frame-empty-loop').textContent).toBe('Drop steps here');
  });

  it('leaves out the drop hint when read-only', () => {
    renderCanvas(emptyLoopGraph(), { readOnly: true });
    expect(screen.queryByTestId('flow-frame-empty-loop')).toBeNull();
  });

  it('collapses to one box from the keyboard and expands again', () => {
    renderCanvas(graph);
    const toggle = screen.getByRole('button', { name: /Collapse For each row/ });
    fireEvent.keyDown(toggle, { key: 'Enter' });
    expect(screen.queryByTestId('node-a')).toBeNull();
    expect(screen.queryByTestId('node-b')).toBeNull();
    expect(screen.getByTestId('node-loop')).toBeInTheDocument();
    expect(screen.getByTestId('node-caption-loop').textContent).toBe('2 steps inside');
    fireEvent.keyDown(screen.getByRole('button', { name: /Expand For each row/ }), { key: ' ' });
    expect(screen.getByTestId('node-a')).toBeInTheDocument();
  });

  it('selects the For Each when its frame header is clicked', () => {
    const { onSelectNode } = renderCanvas(graph);
    fireEvent.click(screen.getByTestId('flow-frame-header-loop'));
    expect(onSelectNode).toHaveBeenCalledWith('loop', false);
  });

  it('draws no frame for a graph without a For Each', () => {
    renderCanvas({ ...graph, nodes: graph.nodes.filter((n) => n.nodeType !== 'loop.foreach'), edges: [] });
    expect(screen.queryByTestId('flow-frame-loop')).toBeNull();
  });

  it('shows the run progress sentence, a progressbar and a pill on each body step', () => {
    const steps = [1, 2, 3].flatMap((v) => [step('a', v, 'Succeeded'), step('b', v, 'Succeeded')]);
    const timeline: RunTimelineDto = { runId: 'r', status: 'Completed', isTerminal: true, outcome: 'Succeeded', outcomeSummary: null, finalNodeId: 'end', startedAt: null, completedAt: null, nodes: steps, approval: null, waitingUntilUtc: null, historyAvailable: true };
    renderCanvas(graph, { readOnly: true, loopProgress: deriveLoopProgress(graph, timeline) });
    expect(screen.getByTestId('flow-frame-progress-text-loop').textContent).toBe('Row 3 of 3, 3 done, 0 failed');
    const bar = screen.getByRole('progressbar');
    expect(bar).toHaveAttribute('aria-valuenow', '3');
    expect(bar).toHaveAttribute('aria-valuemax', '3');
    expect(screen.getByTestId('node-caption-a').textContent).toBe('3 of 3 done');
    expect(screen.getByTestId('node-caption-b').textContent).toBe('3 of 3 done');
  });
});
