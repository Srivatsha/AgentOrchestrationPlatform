// File: useTestRun.test.tsx
// The Studio Test run hook: success lands on the run with Studio as the Back target; failures
// stay in Studio with a message (including the 404 not-promoted wording).
import { describe, it, expect, vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import type { ReactNode } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { IWorkflowRunControlClient } from '../api/runsClient';
import { useTestRun } from './useTestRun';

/** A runs client whose startRun is the given stub; cancel and rerun are unused here. */
function clientWith(startRun: IWorkflowRunControlClient['startRun']): IWorkflowRunControlClient {
  return { startRun, cancelRun: vi.fn(), rerun: vi.fn() } as unknown as IWorkflowRunControlClient;
}

/** Renders the hook inside a router at /workflow-studio and also exposes the current location. */
function setup(workflowId: string, client: IWorkflowRunControlClient) {
  const wrapper = ({ children }: { children: ReactNode }) => <MemoryRouter initialEntries={['/workflow-studio']}>{children}</MemoryRouter>;
  return renderHook(() => ({ run: useTestRun(workflowId, client), location: useLocation() }), { wrapper });
}

describe('useTestRun', () => {
  it('starts the promoted version with an empty input and navigates to the run with Studio as the Back target', async () => {
    const startRun = vi.fn().mockResolvedValue({ runId: 'run-1' });
    const { result } = setup('wf-1', clientWith(startRun));
    await act(() => result.current.run.start());
    expect(startRun).toHaveBeenCalledWith('wf-1', '{}');
    expect(result.current.location.pathname).toBe('/runs/run-1');
    expect(result.current.location.state).toEqual({ from: '/workflow-studio?workflowId=wf-1' });
    expect(result.current.run.state.kind).toBe('idle');
  });

  it('sends the given input JSON to the run', async () => {
    const startRun = vi.fn().mockResolvedValue({ runId: 'run-2' });
    const { result } = setup('wf-1', clientWith(startRun));
    await act(() => result.current.run.start('{"orderId":42}'));
    expect(startRun).toHaveBeenCalledWith('wf-1', '{"orderId":42}');
  });

  it('does nothing without an open workflow', async () => {
    const startRun = vi.fn();
    const { result } = setup('  ', clientWith(startRun));
    await act(() => result.current.run.start());
    expect(startRun).not.toHaveBeenCalled();
  });

  it('stays in Studio and shows the reason when the start fails (quota)', async () => {
    const startRun = vi.fn().mockRejectedValue(new ApiError('Run quota exceeded.', 429, 'unknown'));
    const { result } = setup('wf-1', clientWith(startRun));
    await act(() => result.current.run.start());
    expect(result.current.location.pathname).toBe('/workflow-studio');
    expect(result.current.run.state).toEqual({ kind: 'failed', message: 'Run quota exceeded.' });
  });

  it('for a 404 shows the Gateway title plus the Promote... hint (not-promoted and missing are one response)', async () => {
    const title = "Workflow 'wf-1' has no version promoted to environment 'Dev'.";
    const startRun = vi.fn().mockRejectedValue(new ApiError(title, 404, 'not-found'));
    const { result } = setup('wf-1', clientWith(startRun));
    await act(() => result.current.run.start());
    expect(result.current.location.pathname).toBe('/workflow-studio');
    expect(result.current.run.state).toEqual({ kind: 'failed', message: `${title} Use Promote... to put a version live first.` });
  });

  it('reset clears a failure', async () => {
    const startRun = vi.fn().mockRejectedValue(new Error('network down'));
    const { result } = setup('wf-1', clientWith(startRun));
    await act(() => result.current.run.start());
    expect(result.current.run.state).toEqual({ kind: 'failed', message: 'network down' });
    act(() => result.current.run.reset());
    expect(result.current.run.state.kind).toBe('idle');
  });
});
