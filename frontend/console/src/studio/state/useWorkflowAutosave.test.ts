// File: useWorkflowAutosave.test.ts
// One test per way background saving has lost or corrupted work. Real timers would make these
// races flaky, so the clock is faked and each save's completion is released by hand.

import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { PublishResult } from '../api/publishClient';
import type { WorkflowGraph } from '../domain/types';
import { useWorkflowAutosave, type AutosaveStatus } from './useWorkflowAutosave';

const graphNamed = (name: string): WorkflowGraph => ({
  startNodeId: 's',
  nodes: [{ nodeId: 's', nodeType: 'terminal', displayName: name, properties: {} }],
  edges: [],
});

/** A save the test finishes by hand, so it can act while the save is in flight. */
function deferredSave() {
  const finishers: Array<(result: PublishResult) => void> = [];
  const save = vi.fn((_id: string, _graph: WorkflowGraph, _base: string | null) => new Promise<PublishResult>((resolve) => finishers.push(resolve)));
  return { save, finish: async (versionId: string) => act(async () => finishers.shift()!({ kind: 'saved', workflowVersionId: versionId })) };
}

/** Renders the hook with shared refs, the way the page does. */
function setup(save: (id: string, graph: WorkflowGraph, base: string | null) => Promise<PublishResult>, baseline: string | null, initialGraph: WorkflowGraph, initialId = 'wf-a') {
  const refs = {
    lastSavedGraphJsonRef: { current: baseline },
    baseVersionIdRef: { current: 'base-a' as string | null },
    isSavingRef: { current: false },
    generationRef: { current: 1 },
  };
  const statuses: AutosaveStatus[] = [];
  const onConflict = vi.fn();
  const view = renderHook(
    ({ graph, workflowId }: { graph: WorkflowGraph; workflowId: string }) =>
      useWorkflowAutosave({
        workflowId,
        graph,
        paused: false,
        structurallyBlocked: false,
        debounceMs: 1500,
        ...refs,
        save,
        onStatus: (status) => statuses.push(status),
        onSaved: () => {},
        onConflict,
      }),
    { initialProps: { graph: initialGraph, workflowId: initialId } },
  );
  return { ...view, refs, statuses, onConflict };
}

const advance = (ms: number) => act(async () => vi.advanceTimersByTime(ms));

describe('useWorkflowAutosave', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('saves a changed graph after the pause in editing, against the current base', async () => {
    const { save, finish } = deferredSave();
    const edited = graphNamed('edited');
    const { refs, statuses } = setup(save, JSON.stringify(graphNamed('saved')), edited);

    expect(save).not.toHaveBeenCalled();
    await advance(1500);
    expect(save).toHaveBeenCalledWith('wf-a', edited, 'base-a');

    await finish('v2');
    expect(refs.baseVersionIdRef.current).toBe('v2');
    expect(refs.lastSavedGraphJsonRef.current).toBe(JSON.stringify(edited));
    expect(statuses.at(-1)).toEqual({ kind: 'saved' });
  });

  it('never saves when the real draft was not seen, so a failed load cannot overwrite the workflow', async () => {
    const { save } = deferredSave();
    const { rerender } = setup(save, null, graphNamed('empty placeholder'));

    await advance(5000);
    rerender({ graph: graphNamed('edited placeholder'), workflowId: 'wf-a' });
    await advance(5000);

    expect(save).not.toHaveBeenCalled();
  });

  it('ignores a save that finishes after the author opened another workflow', async () => {
    const { save, finish } = deferredSave();
    const b = graphNamed('workflow b');
    const { refs, rerender, statuses, onConflict } = setup(save, JSON.stringify(graphNamed('saved')), graphNamed('workflow a edit'));

    await advance(1500);
    expect(save).toHaveBeenCalledTimes(1);

    // The author opens B, and B's load finishes before A's save does.
    refs.generationRef.current = 2;
    refs.lastSavedGraphJsonRef.current = JSON.stringify(b);
    refs.baseVersionIdRef.current = 'base-b';
    rerender({ graph: b, workflowId: 'wf-b' });

    await finish('a-new-version');

    expect(refs.baseVersionIdRef.current).toBe('base-b');
    expect(refs.lastSavedGraphJsonRef.current).toBe(JSON.stringify(b));
    expect(statuses.at(-1)).not.toEqual({ kind: 'saved' });
    await advance(5000);
    expect(save).toHaveBeenCalledTimes(1); // B is unchanged, so nothing false gets posted as B.
    expect(onConflict).not.toHaveBeenCalled();
  });

  it('saves an edit made during a slow save, rather than reporting "saved" and forgetting it', async () => {
    const { save, finish } = deferredSave();
    const first = graphNamed('first edit');
    const second = graphNamed('second edit');
    const { rerender, refs, statuses } = setup(save, JSON.stringify(graphNamed('saved')), first);

    await advance(1500);
    rerender({ graph: second, workflowId: 'wf-a' });
    await advance(1500); // Its debounce fires while the first save is still in flight.
    expect(save).toHaveBeenCalledTimes(1);

    await finish('v2');
    await advance(1500);

    expect(save).toHaveBeenCalledTimes(2);
    expect(save).toHaveBeenLastCalledWith('wf-a', second, 'v2');
    await finish('v3');
    expect(refs.lastSavedGraphJsonRef.current).toBe(JSON.stringify(second));
    expect(statuses.at(-1)).toEqual({ kind: 'saved' });
  });

  it('does not retry forever when a save keeps failing and nothing has changed', async () => {
    const save = vi.fn(async (): Promise<PublishResult> => {
      throw new Error('server down');
    });
    const { statuses } = setup(save, JSON.stringify(graphNamed('saved')), graphNamed('edited'));

    await advance(1500);
    await advance(10000);

    expect(save).toHaveBeenCalledTimes(1);
    expect(statuses.at(-1)).toEqual({ kind: 'failed', message: 'server down' });
  });

  it('picks up an edit an explicit save held up, when that save reports it finished', async () => {
    const { save } = deferredSave();
    const { refs, result } = setup(save, JSON.stringify(graphNamed('saved')), graphNamed('edited'));
    refs.isSavingRef.current = true; // An explicit save is running.

    await advance(1500);
    expect(save).not.toHaveBeenCalled();

    refs.isSavingRef.current = false;
    act(() => result.current());
    await advance(1500);

    expect(save).toHaveBeenCalledTimes(1);
  });
});
