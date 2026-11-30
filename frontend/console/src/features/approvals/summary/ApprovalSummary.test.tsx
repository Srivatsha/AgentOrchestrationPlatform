/**
 * File: ApprovalSummary.test.tsx
 * Component tests for the Approvals summary cards and the Project filter (owner, 2026-11-29): each card's number equals the list it opens, Overdue is red with words
 * (not colour alone), the average time and its empty case, a card click opens the right tab with a removable chip held in the URL, the Project filter is held in the
 * URL with an explicit All projects, it scopes the cards, the lists and the tab badges, a project the server does not know is shown as not found, and the accessible
 * names. The client INTERFACE is faked (never the network).
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { FakeApprovalClient, FakeProjectClient, type FakeApprovalOptions } from '@/shared/test/fakeClients';
import { makeApprovalTask } from '@/shared/test/approvalFixtures';
import type { ProjectSummary } from '@/shared/api/IProjectClient';
import type { ApprovalTask } from '@/shared/api/types';
import { ApprovalInboxPage } from '../ApprovalInboxPage';
import { startOfWeekLocal } from './weekWindow';

const SESSION = { userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };
const HOUR = 3_600_000;

/** Shows the router's current search string so a test can read the URL. */
function SearchProbe() {
  return <output data-testid="search">{useLocation().search}</output>;
}

const project = (id: string, name: string): ProjectSummary => ({ projectId: id, tenantId: 't-1', name, description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' });

/** Renders the inbox at an entry URL with a project list. */
function renderPage(client: FakeApprovalClient, entry = '/approvals') {
  return render(
    <AuthContextTestHarness session={SESSION} permissions={[PERMISSIONS.approvalsResolve]}>
      <ClientProvider clients={{ approvalClient: client, projectClient: new FakeProjectClient([project('p-1', 'Claims'), project('p-2', 'Finance')]) }}>
        <MemoryRouter initialEntries={[entry]}>
          <ApprovalInboxPage />
          <SearchProbe />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

const overdue = (id: string) => makeApprovalTask({ taskId: id, nodeName: `Late ${id}`, slaDueAt: new Date(Date.now() - 2 * HOUR), slaBreached: true });
const soon = (id: string) => makeApprovalTask({ taskId: id, nodeName: `Soon ${id}`, slaDueAt: new Date(Date.now() + 3 * HOUR) });
const later = (id: string) => makeApprovalTask({ taskId: id, nodeName: `Later ${id}`, slaDueAt: new Date(Date.now() + 72 * HOUR) });

/** A task decided inside this week, taking `minutes` from request to decision. */
function decided(id: string, minutes: number): ApprovalTask {
  const resolvedAt = new Date(startOfWeekLocal(new Date()).getTime() + HOUR);
  return makeApprovalTask({ taskId: id, nodeName: `Done ${id}`, status: 'Resolved', decision: 'Approved', resolvedByName: 'Jordan Lee', createdAt: new Date(resolvedAt.getTime() - minutes * 60_000), resolvedAt });
}

function fake(tasks: ApprovalTask[], options: FakeApprovalOptions = {}) {
  return new FakeApprovalClient(tasks, undefined, options);
}

describe('summary cards', () => {
  it('shows the numbers, with Overdue red and in words, and the average decision time', async () => {
    const client = fake([overdue('a'), soon('b'), soon('c'), later('d')], { resolved: [decided('r1', 100), decided('r2', 160)] });
    renderPage(client);
    expect(await screen.findByTestId('summary-inbox')).toHaveTextContent('4');
    expect(screen.getByTestId('summary-overdue')).toHaveTextContent('1');
    expect(screen.getByTestId('summary-overdue')).toHaveTextContent('Needs attention');
    expect(screen.getByTestId('summary-overdue').className).toMatch(/border-danger/);
    expect(screen.getByTestId('summary-due')).toHaveTextContent('2');
    expect(screen.getByTestId('summary-completed')).toHaveTextContent('2');
    expect(screen.getByTestId('summary-completed')).toHaveTextContent('avg 2 h 10 min');
  });

  it('has accessible names that carry the number and the action, and the Overdue state in words', async () => {
    renderPage(fake([overdue('a'), soon('b')]));
    expect(await screen.findByRole('button', { name: 'Inbox, 2 waiting. Open the Inbox.' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Overdue, past SLA, 1, needs attention. Show only overdue items in the Inbox.' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Due in 24 hours, 1. Show only items due soon in the Inbox.' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Completed this week, 0\. Show this week's completed items\.$/ })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Approvals summary' })).toBeInTheDocument();
  });

  it('is not red at zero and says no decisions yet with an empty average', async () => {
    renderPage(fake([later('d')]));
    await waitFor(() => expect(screen.getByTestId('summary-inbox')).toHaveTextContent('1'));
    expect(screen.getByTestId('summary-overdue')).not.toHaveTextContent('Needs attention');
    expect(screen.getByTestId('summary-overdue').className).not.toMatch(/border-danger/);
    expect(screen.getByTestId('summary-completed')).toHaveTextContent('No decisions yet');
    expect(screen.getByTestId('summary-completed')).not.toHaveTextContent('avg');
  });

  it('opens the Inbox filtered to overdue with a removable chip, and the card number equals the rows shown', async () => {
    const client = fake([overdue('a'), overdue('b'), soon('c')]);
    renderPage(client);
    await waitFor(() => expect(screen.getByTestId('summary-overdue')).toHaveTextContent('2'));
    fireEvent.click(screen.getByTestId('summary-overdue'));
    expect(screen.getByTestId('search').textContent).toBe('?filter=overdue');
    expect(await screen.findByTestId('filter-chip')).toHaveTextContent('Overdue (past SLA)');
    await waitFor(() => expect(screen.getAllByTestId(/^approval-row-/)).toHaveLength(2));
    expect(client.filterCalls.at(-1)).toEqual({ list: 'pending', filter: { projectId: null, sla: 'overdue' } });
    expect(screen.getByTestId('summary-overdue')).toHaveAttribute('aria-pressed', 'true');
    fireEvent.click(screen.getByRole('button', { name: 'Remove filter: Overdue (past SLA)' }));
    expect(screen.getByTestId('search').textContent).toBe('');
    await waitFor(() => expect(screen.getAllByTestId(/^approval-row-/)).toHaveLength(3));
    expect(screen.queryByTestId('filter-chip')).toBeNull();
  });

  it('opens the Inbox filtered to due soon', async () => {
    const client = fake([overdue('a'), soon('b'), soon('c')]);
    renderPage(client);
    await waitFor(() => expect(screen.getByTestId('summary-due')).toHaveTextContent('2'));
    fireEvent.click(screen.getByTestId('summary-due'));
    expect(screen.getByTestId('search').textContent).toBe('?filter=due24h');
    expect(await screen.findByTestId('filter-chip')).toHaveTextContent('Due in 24 h');
    await waitFor(() => expect(screen.getAllByTestId(/^approval-row-/)).toHaveLength(2));
  });

  it('opens Completed filtered to this week with the week start as the filter, and the number equals the rows', async () => {
    const old = makeApprovalTask({ taskId: 'old', nodeName: 'Old one', status: 'Resolved', decision: 'Approved', resolvedAt: new Date(startOfWeekLocal(new Date()).getTime() - HOUR) });
    const client = fake([], { resolved: [decided('r1', 30), decided('r2', 30), old] });
    renderPage(client);
    await waitFor(() => expect(screen.getByTestId('summary-completed')).toHaveTextContent('2'));
    fireEvent.click(screen.getByTestId('summary-completed'));
    expect(screen.getByTestId('search').textContent).toBe('?view=completed&filter=week');
    expect(await screen.findByTestId('filter-chip')).toHaveTextContent('Completed this week');
    await waitFor(() => expect(screen.getAllByTestId(/^resolved-row-/)).toHaveLength(2));
    expect(client.filterCalls.at(-1)?.filter?.since).toBe(startOfWeekLocal(new Date()).toISOString());
    expect(screen.getByRole('tab', { name: 'Completed', selected: true })).toBeInTheDocument();
  });

  it('opens the same state from a link held in the URL', async () => {
    renderPage(fake([overdue('a'), soon('b')]), '/approvals?filter=overdue');
    expect(await screen.findByTestId('filter-chip')).toHaveTextContent('Overdue (past SLA)');
    await waitFor(() => expect(screen.getAllByTestId(/^approval-row-/)).toHaveLength(1));
  });
});

describe('project filter', () => {
  it('lists the reachable projects with an explicit All projects and holds the choice in the URL', async () => {
    const client = fake([soon('a')]);
    renderPage(client);
    const select = await screen.findByRole('combobox', { name: 'Project' });
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['All projects', 'Claims', 'Finance']);
    fireEvent.change(select, { target: { value: 'p-1' } });
    expect(screen.getByTestId('search').textContent).toBe('?projectId=p-1');
    await waitFor(() => expect(client.summaryCalls.at(-1)?.projectId).toBe('p-1'));
    await waitFor(() => expect(client.filterCalls.at(-1)).toEqual({ list: 'pending', filter: { projectId: 'p-1', sla: undefined } }));
    fireEvent.change(screen.getByRole('combobox', { name: 'Project' }), { target: { value: '' } });
    expect(screen.getByTestId('search').textContent).toBe('');
    await waitFor(() => expect(client.summaryCalls.at(-1)?.projectId).toBeNull());
  });

  it('keeps the project when a tab or a card is chosen', async () => {
    renderPage(fake([overdue('a')]), '/approvals?projectId=p-2');
    fireEvent.click(await screen.findByRole('tab', { name: /^Team/ }));
    expect(screen.getByTestId('search').textContent).toBe('?projectId=p-2&view=team');
    fireEvent.click(screen.getByTestId('summary-overdue'));
    expect(screen.getByTestId('search').textContent).toBe('?projectId=p-2&filter=overdue');
  });

  it('reads the summary for the URL project and filters the Team and Completed lists by it', async () => {
    const client = fake([soon('a')], { resolved: [decided('r1', 10)] });
    renderPage(client, '/approvals?projectId=p-1&view=completed');
    await waitFor(() => expect(client.summaryCalls[0]?.projectId).toBe('p-1'));
    await waitFor(() => expect(client.filterCalls.some((c) => c.list === 'resolved' && c.filter?.projectId === 'p-1')).toBe(true));
    fireEvent.click(screen.getByRole('tab', { name: /^Team/ }));
    await waitFor(() => expect(client.filterCalls.some((c) => c.list === 'team' && c.filter?.projectId === 'p-1')).toBe(true));
  });

  it('shows a project the server does not know as not found, never as data, and offers All projects', async () => {
    const client = fake([soon('a')], { summaryError: new ApiError('Project not found.', 404, 'not-found') });
    renderPage(client, '/approvals?projectId=not-mine');
    expect(await screen.findByTestId('project-not-found')).toHaveTextContent('That project was not found, or you cannot reach it.');
    expect(screen.getByTestId('summary-inbox')).toHaveTextContent('–');
    fireEvent.click(screen.getByRole('button', { name: 'Show all projects' }));
    expect(screen.getByTestId('search').textContent).toBe('');
  });

  it('puts the project-scoped numbers on the tab badges', async () => {
    renderPage(fake([soon('a'), soon('b')]), '/approvals?projectId=p-1');
    expect(await screen.findByRole('tab', { name: 'Inbox, 2 waiting' })).toBeInTheDocument();
  });
});
