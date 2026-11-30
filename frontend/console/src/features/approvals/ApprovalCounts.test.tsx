/**
 * File: ApprovalCounts.test.tsx
 * Tests for the approval counts (owner, 2026-11-29): the tab labels (Inbox, Team, Project links, Completed), a badge on each waiting tab that is hidden at zero and
 * named for screen readers, the left-menu Approvals badge ("Approvals, 3 waiting"), the 30 second refresh, the refresh right after a decision, the old
 * `?view=resolved` and `?view=pending` links being rewritten, and no badge when the user lacks the approvals permission. The client INTERFACE is faked (never the network).
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { FakeApprovalClient, FakeProjectClient } from '@/shared/test/fakeClients';
import { makeApprovalTask } from '@/shared/test/approvalFixtures';
import { AppShell } from '@/app/AppShell';
import { ApprovalInboxPage } from './ApprovalInboxPage';
import { ApprovalCountsProvider } from './counts/ApprovalCountsProvider';

const SESSION = { userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** Shows the router's current search string so a test can read the URL. */
function SearchProbe() {
  return <output data-testid="search">{useLocation().search}</output>;
}

/** Renders the inbox inside the shared counts provider, with the location probe. */
function renderPage(client: FakeApprovalClient, entry = '/approvals', permissions: readonly string[] = [PERMISSIONS.approvalsResolve], pollMs?: number) {
  return render(
    <AuthContextTestHarness session={SESSION} permissions={permissions}>
      <ClientProvider clients={{ approvalClient: client, projectClient: new FakeProjectClient() }}>
        <MemoryRouter initialEntries={[entry]}>
          <ApprovalCountsProvider pollMs={pollMs}>
            <ApprovalInboxPage />
          </ApprovalCountsProvider>
          <SearchProbe />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

const task = (id: string, name: string) => makeApprovalTask({ taskId: id, nodeName: name });

describe('approval tab counts', () => {
  it('shows Inbox, Team and Completed tabs with a badge on each waiting tab and none on Completed', async () => {
    const client = new FakeApprovalClient([task('a', 'Step A'), task('b', 'Step B')], undefined, { team: [task('a', 'Step A'), task('b', 'Step B'), task('c', 'Step C'), task('d', 'Step D'), task('e', 'Step E')] });
    renderPage(client);
    expect(await screen.findByRole('tab', { name: 'Inbox, 2 waiting' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Team, 5 waiting' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Completed' })).toBeInTheDocument();
    expect(screen.getByTestId('tab-count-inbox')).toHaveTextContent('2');
    expect(screen.getByTestId('tab-count-team')).toHaveTextContent('5');
    expect(screen.queryByTestId('tab-count-completed')).toBeNull();
    expect(screen.queryByRole('tab', { name: /Waiting for me|Decided/ })).toBeNull();
  });

  it('hides a badge when its count is zero', async () => {
    const client = new FakeApprovalClient([], undefined, {});
    renderPage(client);
    await waitFor(() => expect(client.countCalls).toBeGreaterThan(0));
    expect(await screen.findByRole('tab', { name: 'Inbox' })).toBeInTheDocument();
    expect(screen.queryByTestId('tab-count-inbox')).toBeNull();
    expect(screen.queryByTestId('tab-count-team')).toBeNull();
  });

  it('shows the Project links badge to a publish holder, from the links count', async () => {
    const client = new FakeApprovalClient([], undefined, { links: 3 });
    renderPage(client, '/approvals', [PERMISSIONS.approvalsResolve, PERMISSIONS.connectorsPublish]);
    expect(await screen.findByRole('tab', { name: 'Project links, 3 waiting' })).toBeInTheDocument();
    expect((await screen.findAllByRole('tab')).map((t) => t.textContent?.replace(/, \d+ waiting/, '').replace(/\d+$/, ''))).toEqual(['Inbox', 'Team', 'Project links', 'Completed']);
  });

  it('reads the counts again right after a decision', async () => {
    const client = new FakeApprovalClient([task('a', 'Step A')]);
    renderPage(client);
    await screen.findByRole('tab', { name: 'Inbox, 1 waiting' });
    const before = client.countCalls;
    fireEvent.click(await screen.findByRole('button', { name: 'Review approval: Step A' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Submit decision' }));
    await waitFor(() => expect(client.resolveCalls.length).toBe(1));
    await waitFor(() => expect(client.countCalls).toBeGreaterThan(before));
  });

  describe('every 30 seconds', () => {
    beforeEach(() => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
    });
    afterEach(() => {
      vi.useRealTimers();
    });

    it('reads the counts again on the poll interval', async () => {
      const client = new FakeApprovalClient([task('a', 'Step A')]);
      renderPage(client, '/approvals', [PERMISSIONS.approvalsResolve], 30_000);
      await waitFor(() => expect(client.countCalls).toBe(1));
      await act(async () => {
        await vi.advanceTimersByTimeAsync(30_000);
      });
      await waitFor(() => expect(client.countCalls).toBe(2));
    });
  });

  it('shows no badge and reads no counts without the approvals permission', async () => {
    const client = new FakeApprovalClient([task('a', 'Step A')]);
    renderPage(client, '/approvals', [PERMISSIONS.runsView]);
    await screen.findByRole('tab', { name: 'Inbox' });
    expect(client.countCalls).toBe(0);
    expect(screen.queryByTestId('tab-count-inbox')).toBeNull();
  });
});

describe('approval view URLs', () => {
  it('rewrites the old ?view=resolved to ?view=completed and shows the Completed tab', async () => {
    renderPage(new FakeApprovalClient([], undefined, { resolved: [] }), '/approvals?view=resolved');
    expect(await screen.findByRole('tab', { name: 'Completed', selected: true })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('search').textContent).toBe('?view=completed'));
  });

  it('drops the old ?view=pending to the plain Inbox address, keeping other parameters', async () => {
    renderPage(new FakeApprovalClient([task('a', 'Step A')]), '/approvals?view=pending&other=1');
    expect(await screen.findByRole('tab', { name: /^Inbox/, selected: true })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('search').textContent).toBe('?other=1'));
  });

  it('opens ?view=completed directly', async () => {
    renderPage(new FakeApprovalClient([]), '/approvals?view=completed');
    expect(await screen.findByRole('tab', { name: 'Completed', selected: true })).toBeInTheDocument();
    expect(await screen.findByText('No completed approvals yet.')).toBeInTheDocument();
  });
});

describe('left menu Approvals badge', () => {
  /** Renders the real shell with the Approvals route; the shell mounts the counts provider. */
  function renderShell(client: FakeApprovalClient, permissions: readonly string[] = [PERMISSIONS.approvalsResolve]) {
    return render(
      <AuthContextTestHarness session={SESSION} permissions={permissions}>
        <ClientProvider clients={{ approvalClient: client, projectClient: new FakeProjectClient() }}>
          <MemoryRouter initialEntries={['/approvals']}>
            <Routes>
              <Route element={<AppShell />}>
                <Route path="/approvals" element={<p>approvals page</p>} />
              </Route>
            </Routes>
          </MemoryRouter>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
  }

  it('shows the total waiting (Inbox plus Project links) with an accessible name', async () => {
    renderShell(new FakeApprovalClient([task('a', 'A'), task('b', 'B')], undefined, { links: 1, team: [task('a', 'A'), task('b', 'B'), task('c', 'C'), task('d', 'D')] }));
    const link = await screen.findByRole('link', { name: 'Approvals, 3 waiting' });
    expect(within(link).getByTestId('nav-badge')).toHaveTextContent('3');
  });

  it('shows no badge at zero', async () => {
    renderShell(new FakeApprovalClient([]));
    const link = await screen.findByRole('link', { name: 'Approvals' });
    expect(within(link).queryByTestId('nav-badge')).toBeNull();
  });
});
