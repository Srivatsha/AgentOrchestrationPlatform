/**
 * File: useRunTimeline.test.tsx
 * Proves the live-refresh rules of the run detail: polling STOPS for good at a final state, PAUSES
 * while the tab is hidden and resumes (with an immediate read) when it is visible again, stops on
 * unmount, tolerates a transient failure, and gives up at once on 403/404. Uses a faked
 * `IRunTimelineReadClient` and fake timers; no network.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { IRunTimelineReadClient } from '@/features/studio/api/runsClient';
import type { RunTimelineDto } from '@/features/studio/domain/runs/runView';
import { makeTimeline } from '@/shared/test/runFixtures';
import { useRunTimeline } from './useRunTimeline';

/** Sets `document.hidden` and fires `visibilitychange`, as a browser does when the tab changes. */
function setHidden(hidden: boolean): void {
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
  document.dispatchEvent(new Event('visibilitychange'));
}

/** A client that returns each queued reply in turn (the last one repeats); a reply may be an error. */
function clientReturning(replies: Array<RunTimelineDto | ApiError>): IRunTimelineReadClient & { getTimeline: ReturnType<typeof vi.fn> } {
  let i = 0;
  return {
    getTimeline: vi.fn(async () => {
      const reply = replies[Math.min(i++, replies.length - 1)];
      if (reply instanceof ApiError) throw reply;
      return reply;
    }),
  };
}

/** Renders the hook inside a ClientProvider carrying the fake client. */
function render(client: IRunTimelineReadClient, runId: string | null = 'r1') {
  /** Test wrapper that injects the fake timeline client. */
  const wrapper = ({ children }: { children: ReactNode }) => <ClientProvider clients={{ runTimelineClient: client }}>{children}</ClientProvider>;
  return renderHook(() => useRunTimeline(runId), { wrapper });
}

/** Advances fake time inside act so state updates flush. */
async function tick(ms: number): Promise<void> {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
}

describe('useRunTimeline', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    setHidden(false);
  });
  afterEach(() => {
    vi.useRealTimers();
    setHidden(false);
  });

  it('keeps reading a live run and stops for good once the run is final', async () => {
    const client = clientReturning([makeTimeline(), makeTimeline(), makeTimeline({ status: 'Completed', isTerminal: true, outcome: 'Succeeded' })]);
    const { result } = render(client);
    await tick(0);
    expect(result.current.timeline?.status).toBe('Running');

    await tick(1600);
    await tick(1600);
    expect(result.current.timeline?.isTerminal).toBe(true);

    const calls = client.getTimeline.mock.calls.length;
    await tick(60_000);
    expect(client.getTimeline.mock.calls.length).toBe(calls);
  });

  it('pauses while the tab is hidden and reads again as soon as it is visible', async () => {
    const client = clientReturning([makeTimeline()]);
    const { result } = render(client);
    await tick(0);
    const afterFirst = client.getTimeline.mock.calls.length;

    act(() => setHidden(true));
    expect(result.current.paused).toBe(true);
    await tick(60_000);
    expect(client.getTimeline.mock.calls.length).toBe(afterFirst);

    await act(async () => {
      setHidden(false);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.paused).toBe(false);
    expect(client.getTimeline.mock.calls.length).toBe(afterFirst + 1);
    // And it is polling again (the run is a minute old by now, so the cadence has backed off to 3 s).
    await tick(3100);
    expect(client.getTimeline.mock.calls.length).toBeGreaterThan(afterFirst + 1);
  });

  it('stops polling when unmounted', async () => {
    const client = clientReturning([makeTimeline()]);
    const { unmount } = render(client);
    await tick(0);
    unmount();
    const calls = client.getTimeline.mock.calls.length;
    await tick(60_000);
    expect(client.getTimeline.mock.calls.length).toBe(calls);
  });

  it('tolerates a transient failure, shows a warning, and recovers', async () => {
    const client = clientReturning([makeTimeline(), new ApiError('Network down', null, 'network'), makeTimeline({ cancellationRequested: true })]);
    const { result } = render(client);
    await tick(0);
    await tick(1600);
    expect(result.current.warning).toMatch(/Retrying/);
    expect(result.current.timeline).not.toBeNull();
    await tick(1600);
    expect(result.current.warning).toBeNull();
    expect(result.current.timeline?.cancellationRequested).toBe(true);
  });

  it('stops at once on 403 and exposes the error', async () => {
    const client = clientReturning([new ApiError('Forbidden', 403, 'forbidden')]);
    const { result } = render(client);
    await tick(0);
    expect(result.current.error?.status).toBe(403);
    const calls = client.getTimeline.mock.calls.length;
    await tick(60_000);
    expect(client.getTimeline.mock.calls.length).toBe(calls);
  });

  it('gives up after repeated failures', async () => {
    const client = clientReturning([new ApiError('boom', 500, 'unknown')]);
    const { result } = render(client);
    for (let i = 0; i < 6; i += 1) await tick(6500);
    expect(result.current.error).not.toBeNull();
    const calls = client.getTimeline.mock.calls.length;
    await tick(60_000);
    expect(client.getTimeline.mock.calls.length).toBe(calls);
  });

  it('refresh reads straight away', async () => {
    const client = clientReturning([makeTimeline(), makeTimeline({ cancellationRequested: true })]);
    const { result } = render(client);
    await tick(0);
    await act(async () => {
      result.current.refresh();
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.timeline?.cancellationRequested).toBe(true);
  });
});
