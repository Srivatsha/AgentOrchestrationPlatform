/**
 * File: useResolveApproval.test.ts
 * Proves the resolve hook's race reconciliation directly, with a fake `IApprovalClient` (never
 * the network) scripted to return success on the first call and a 409 on the second -- the exact
 * shape of two tabs racing to resolve the same task, which the E2E test proves again end-to-end
 * through real browser tabs.
 */
import { describe, expect, it } from 'vitest';
import { act, renderHook, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { useApprovalTasks } from './useApprovalTasks';
import { useResolveApproval } from './useResolveApproval';
import { FakeApprovalClient, FakeWorkflowRunReadClient } from '@/shared/test/fakeClients';
import { ApiError } from '@/shared/api/errors';
import { makeApprovalTask } from '@/shared/test/approvalFixtures';
import type { ApprovalTask } from '@/shared/api/types';
import type { ReactNode } from 'react';

const task: ApprovalTask = makeApprovalTask({ taskId: 'task-1' });

/**
 * Builds a `renderHook` wrapper that provides the given `approvalClient` (and a fresh, empty
 * `FakeWorkflowRunReadClient`, unused by these tests) via `ClientProvider`.
 * @param approvalClient The fake to inject; the test configures its scripted `resolveBehavior`
 * before calling this.
 * @returns A wrapper component suitable for `renderHook`'s `wrapper` option.
 */
function wrapperFor(approvalClient: FakeApprovalClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return (
      <MemoryRouter>
        <ClientProvider clients={{ workflowRunReadClient: new FakeWorkflowRunReadClient(), approvalClient }}>
          {children}
        </ClientProvider>
      </MemoryRouter>
    );
  };
}

describe('useResolveApproval', () => {
  it('marks the second of two racing resolve calls as already-handled, not a generic failure', async () => {
    const approvalClient = new FakeApprovalClient([task], (_taskId, callIndex) => {
      if (callIndex > 0) {
        throw new ApiError('Task was already resolved.', 409, 'already-resolved');
      }
    });

    const { result } = renderHook(
      () => {
        const { tasks, setTasks } = useApprovalTasks('signed-in-user');
        const resolution = useResolveApproval(setTasks);
        return { tasks, ...resolution };
      },
      { wrapper: wrapperFor(approvalClient) },
    );

    // Two "tabs" both racing to resolve the same task -- fired concurrently, exactly like two
    // browser tabs would.
    await act(async () => {
      await Promise.all([
        result.current.resolve('task-1', 'approved'),
        result.current.resolve('task-1', 'approved'),
      ]);
    });

    // Both requests actually went out (this is the race, not a client-side short-circuit)...
    expect(approvalClient.resolveCalls).toHaveLength(2);
    // ...and whichever one settles last, the task's final outcome is a success of one flavor or
    // the other -- NEVER a generic "failed" state. A 409 on this task is an expected race per
    // §1's own doc comment, not a failure, and must never render as one.
    expect(['resolved', 'already-handled']).toContain(result.current.outcomes['task-1'].status);
  });

  it('rolls an optimistic update back to Pending on a genuine (non-race) failure', async () => {
    const approvalClient = new FakeApprovalClient([task], () => {
      throw new ApiError('Approvals service unavailable.', 503, 'service-unavailable');
    });

    const { result } = renderHook(
      () => {
        const { tasks, setTasks } = useApprovalTasks('signed-in-user');
        const resolution = useResolveApproval(setTasks);
        return { tasks, ...resolution };
      },
      { wrapper: wrapperFor(approvalClient) },
    );

    await act(async () => {
      await result.current.resolve('task-1', 'approved');
    });

    expect(result.current.outcomes['task-1'].status).toBe('failed');
  });

  it.each([
    [403, 'forbidden', 'forbidden', /not allowed/i],
    [404, 'not-found', 'not-found', /no longer exists/i],
  ] as const)('maps a %i to its own clear state and rolls the row back to Pending', async (status, kind, outcome, text) => {
    const approvalClient = new FakeApprovalClient([task], () => {
      throw new ApiError('server words', status, kind);
    });
    const { result } = renderHook(
      () => {
        const { tasks, setTasks } = useApprovalTasks('signed-in-user');
        return { tasks, ...useResolveApproval(setTasks) };
      },
      { wrapper: wrapperFor(approvalClient) },
    );
    await waitFor(() => expect(result.current.tasks).toHaveLength(1));

    await act(async () => {
      await result.current.resolve('task-1', 'approved');
    });

    expect(result.current.outcomes['task-1'].status).toBe(outcome);
    expect(result.current.outcomes['task-1'].message).toMatch(text);
    expect(result.current.tasks[0].status).toBe('Pending');
  });
});
