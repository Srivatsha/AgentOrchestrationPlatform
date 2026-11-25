/**
 * File: useRunSteps.test.tsx
 * Tests of the live read of a run's steps: it reads again every 3 seconds while the run is not terminal, stops for good once
 * `isTerminal` is true, keeps the last answer through a failed refresh, and stops on a 404.
 */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunStepsQuery } from '@/shared/api/IRunStepsClient';
import { RUN_STEPS_POLL_MS, useRunSteps } from './useRunSteps';
import { makeItem, makePage, makeStepsClient } from './stepsFixtures';

const QUERY: RunStepsQuery = { page: 1, pageSize: 25, outcome: 'all', kind: '', q: '' };

afterEach(() => vi.useRealTimers());

/** Renders the hook with a client. */
function setup(client: ReturnType<typeof makeStepsClient>) {
  return renderHook(() => useRunSteps('run-1', QUERY), {
    wrapper: ({ children }: { children: ReactNode }) => <ClientProvider clients={{ runStepsClient: client }}>{children}</ClientProvider>,
  });
}

describe('useRunSteps', () => {
  it('polls every 3 seconds while the run is going and stops once it is terminal', async () => {
    vi.useFakeTimers();
    let calls = 0;
    const client = makeStepsClient(() => {
      calls += 1;
      return makePage([makeItem()], { isTerminal: calls >= 3 });
    });
    const { result } = setup(client);
    await act(async () => {});
    expect(client.getSteps).toHaveBeenCalledTimes(1);
    expect(result.current.data?.isTerminal).toBe(false);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(RUN_STEPS_POLL_MS);
    });
    expect(client.getSteps).toHaveBeenCalledTimes(2);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(RUN_STEPS_POLL_MS);
    });
    expect(client.getSteps).toHaveBeenCalledTimes(3);
    expect(result.current.data?.isTerminal).toBe(true);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(RUN_STEPS_POLL_MS * 5);
    });
    expect(client.getSteps).toHaveBeenCalledTimes(3);
  });

  it('keeps the last answer when a refresh fails and tries again', async () => {
    vi.useFakeTimers();
    const client = makeStepsClient(makePage([makeItem()], { isTerminal: false }));
    const { result } = setup(client);
    await act(async () => {});
    client.getSteps.mockRejectedValueOnce(new ApiError('boom', 500, 'unknown'));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(RUN_STEPS_POLL_MS);
    });
    expect(result.current.data).not.toBeNull();
    expect(result.current.error).toBeNull();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(RUN_STEPS_POLL_MS);
    });
    expect(client.getSteps).toHaveBeenCalledTimes(3);
  });

  it('stops on a 404 and reports it', async () => {
    vi.useFakeTimers();
    const client = makeStepsClient();
    client.getSteps.mockRejectedValue(new ApiError('The step was not found.', 404, 'not-found'));
    const { result } = setup(client);
    await act(async () => {});
    expect(result.current.error?.status).toBe(404);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(RUN_STEPS_POLL_MS * 3);
    });
    expect(client.getSteps).toHaveBeenCalledTimes(1);
  });
});
