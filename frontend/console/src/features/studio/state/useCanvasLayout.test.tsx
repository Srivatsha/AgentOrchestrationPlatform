// File: useCanvasLayout.test.tsx
// Proves the layout hook's load/merge/prune rule (planLayoutLoad) and its persistence behavior
// against a fake IWorkflowLayoutClient: saved positions overlay the auto layout, a drag/nudge
// produces ONE debounced save, loading never saves, Tidy clears and saves, and nothing is written
// before the saved layout has been read.

import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { WorkflowGraph } from '../domain/types';
import type { IWorkflowLayoutClient, WorkflowLayout } from '../api/workflowLayoutClient';
import { computeLayout } from '../components/Canvas/layout';
import { LAYOUT_SAVE_DEBOUNCE_MS, planLayoutLoad, useCanvasLayout } from './useCanvasLayout';

const graph: WorkflowGraph = {
  startNodeId: 'a',
  nodes: [
    { nodeId: 'a', nodeType: 'terminal', properties: {} },
    { nodeId: 'b', nodeType: 'agent.run', properties: {} },
  ],
  edges: [{ edgeId: 'e', fromNodeId: 'a', toNodeId: 'b', conditionType: 'Always' }],
};

function fakeClient(saved: WorkflowLayout | null) {
  return {
    load: vi.fn().mockResolvedValue(saved),
    save: vi.fn().mockResolvedValue(undefined),
  } satisfies IWorkflowLayoutClient;
}

afterEach(() => vi.useRealTimers());

describe('planLayoutLoad', () => {
  const saved: WorkflowLayout = { positions: new Map([['a', { x: 1, y: 2 }], ['gone', { x: 9, y: 9 }]]), direction: 'vertical' };

  it('prunes positions for nodes the graph no longer has', () => {
    const plan = planLayoutLoad(saved, new Set(['a', 'b']), 'vertical');
    expect(Array.from(plan.overrides.keys())).toEqual(['a']);
  });

  it('adopts the saved direction only when it differs from the current one', () => {
    expect(planLayoutLoad(saved, new Set(['a']), 'horizontal').adoptDirection).toBe('vertical');
    expect(planLayoutLoad(saved, new Set(['a']), 'vertical').adoptDirection).toBeNull();
  });
});

describe('useCanvasLayout', () => {
  const baseOptions = { graph, direction: 'horizontal' as const, workflowId: 'wf-1', graphReady: true, onAdoptDirection: () => undefined };

  it('overlays saved positions on the auto layout once loaded, without saving', async () => {
    const client = fakeClient({ positions: new Map([['b', { x: 500, y: 300 }]]), direction: 'horizontal' });
    const { result } = renderHook(() => useCanvasLayout({ ...baseOptions, client }));

    await waitFor(() => expect(result.current.positions.get('b')).toEqual({ x: 500, y: 300 }));
    expect(result.current.positions.get('a')).toEqual(computeLayout(graph, 'horizontal').get('a'));
    expect(result.current.hasOverrides).toBe(true);
    expect(client.save).not.toHaveBeenCalled();
  });

  it('coalesces a burst of drag updates into one debounced save of the final positions', async () => {
    const client = fakeClient(null);
    const { result } = renderHook(() => useCanvasLayout({ ...baseOptions, client }));
    await waitFor(() => expect(client.load).toHaveBeenCalled());
    await act(async () => undefined); // let the "nothing saved" result enable saving

    vi.useFakeTimers();
    act(() => result.current.setNodePositions(new Map([['b', { x: 100, y: 100 }]])));
    act(() => vi.advanceTimersByTime(LAYOUT_SAVE_DEBOUNCE_MS / 2));
    act(() => result.current.setNodePositions(new Map([['b', { x: 150, y: 160 }]])));
    act(() => vi.advanceTimersByTime(LAYOUT_SAVE_DEBOUNCE_MS - 1));
    expect(client.save).not.toHaveBeenCalled();
    act(() => vi.advanceTimersByTime(2));

    expect(client.save).toHaveBeenCalledTimes(1);
    const [id, layout] = client.save.mock.calls[0];
    expect(id).toBe('wf-1');
    expect(layout.positions.get('b')).toEqual({ x: 150, y: 160 });
    expect(layout.direction).toBe('horizontal');
  });

  it('Tidy clears hand-placed positions and saves an empty layout', async () => {
    const client = fakeClient({ positions: new Map([['b', { x: 500, y: 300 }]]), direction: 'horizontal' });
    const { result } = renderHook(() => useCanvasLayout({ ...baseOptions, client }));
    await waitFor(() => expect(result.current.hasOverrides).toBe(true));

    vi.useFakeTimers();
    act(() => result.current.tidy());
    act(() => vi.advanceTimersByTime(5));

    expect(result.current.hasOverrides).toBe(false);
    expect(result.current.positions.get('b')).toEqual(computeLayout(graph, 'horizontal').get('b'));
    expect(client.save).toHaveBeenCalledTimes(1);
    expect(client.save.mock.calls[0][1].positions.size).toBe(0);
  });

  it('does not save for an unsaved (no workflow id) session', async () => {
    const client = fakeClient(null);
    const { result } = renderHook(() => useCanvasLayout({ ...baseOptions, workflowId: '', client }));
    vi.useFakeTimers();
    act(() => result.current.setNodePositions(new Map([['b', { x: 1, y: 1 }]])));
    act(() => vi.advanceTimersByTime(LAYOUT_SAVE_DEBOUNCE_MS * 2));
    expect(client.load).not.toHaveBeenCalled();
    expect(client.save).not.toHaveBeenCalled();
    expect(result.current.positions.get('b')).toEqual({ x: 1, y: 1 }); // still works locally
  });

  it('does not apply the saved layout until the graph is ready, then prunes against the real graph', async () => {
    const client = fakeClient({ positions: new Map([['b', { x: 500, y: 300 }], ['stale', { x: 1, y: 1 }]]), direction: 'horizontal' });
    const { result, rerender } = renderHook((props: { ready: boolean }) => useCanvasLayout({ ...baseOptions, graphReady: props.ready, client }), {
      initialProps: { ready: false },
    });
    await waitFor(() => expect(client.load).toHaveBeenCalled());
    await act(async () => undefined);
    expect(result.current.hasOverrides).toBe(false);

    rerender({ ready: true });
    await waitFor(() => expect(result.current.positions.get('b')).toEqual({ x: 500, y: 300 }));
    expect(result.current.positions.has('stale')).toBe(false);
  });

  it('adopts the saved direction without wiping the loaded positions', async () => {
    const client = fakeClient({ positions: new Map([['b', { x: 500, y: 300 }]]), direction: 'vertical' });
    const adopt = vi.fn();
    const { result, rerender } = renderHook((props: { direction: 'horizontal' | 'vertical' }) => useCanvasLayout({ ...baseOptions, direction: props.direction, onAdoptDirection: adopt, client }), {
      initialProps: { direction: 'horizontal' as 'horizontal' | 'vertical' },
    });
    await waitFor(() => expect(adopt).toHaveBeenCalledWith('vertical'));
    rerender({ direction: 'vertical' }); // the page applies the adopted direction
    await act(async () => undefined);
    expect(result.current.positions.get('b')).toEqual({ x: 500, y: 300 });
    expect(client.save).not.toHaveBeenCalled();
  });
});
