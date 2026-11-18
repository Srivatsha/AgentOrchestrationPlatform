/**
 * File: ProjectsPage.crud.test.tsx
 * Added by build-console-module-tests. The Projects page's list, create and edit flows with
 * `IProjectClient` and `IDashboardClient` faked (never the network): the all-projects table lists only
 * Active projects and an empty state otherwise; a load failure is an alert; the selected project shows
 * its metrics; create sends the trimmed name and a null description when blank and shows the API
 * message on failure; edit pre-fills, saves trimmed values, and names a duplicate on 409.
 * (Archive, gating and the selector are covered by the sibling ProjectsPage.*.test.tsx files.)
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ProjectSummary } from '@/shared/api/IProjectClient';
import { FakeDashboardClient, FakeProjectClient } from '@/shared/test/fakeClients';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

/** Builds a project with defaults. */
function project(over: Partial<ProjectSummary>): ProjectSummary {
  return { projectId: 'p-1', tenantId: 't', name: 'Claims', description: 'Claims work', statusCode: 'Active', createdBy: 'u', createdAt: '', ...over };
}

const SUMMARY = {
  runs: { queued: 0, running: 0, paused: 0, completed: 0, failed: 0, cancelled: 0, successRatePercent: null },
  approvals: { pendingCount: 0, breachedCount: 0, medianResolutionMinutes: null },
  queues: { newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0, averageProcessingSeconds: null },
  cost: { totalCostUsd: 0, totalPromptTokens: 0, totalCompletionTokens: 0, callCount: 0 },
  agentActivity: { activeSessionCount: 0, totalSessionCountInWindow: 0 },
};

const METRICS = {
  workflowCount: 7,
  runs: { queued: 0, running: 0, paused: 0, completed: 0, failed: 0, cancelled: 0, successRatePercent: 90 },
  assetCount: 4,
  queueItems: { newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0, averageProcessingSeconds: null },
};

/** Renders the page at the given path over recording fakes. */
function renderPage(projectClient: FakeProjectClient, path = '/projects') {
  const dashboardClient = new FakeDashboardClient(SUMMARY, METRICS);
  render(
    <AuthContextTestHarness session={null} permissions={ALL_CODES}>
      <ClientProvider clients={{ projectClient, dashboardClient }}>
        <MemoryRouter initialEntries={[path]}>
          <Routes>
            <Route path="/projects" element={<ProjectsPage />} />
            <Route path="/projects/:projectId" element={<ProjectsPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return dashboardClient;
}

describe('ProjectsPage list', () => {
  it('lists only Active projects as links in the all-projects table', async () => {
    renderPage(new FakeProjectClient([project({}), project({ projectId: 'p-2', name: 'Old one', statusCode: 'Archived' })]));
    const table = await screen.findByRole('table', { name: 'All projects' });
    expect(within(table).getByRole('link', { name: 'Claims' })).toHaveAttribute('href', '/projects/p-1');
    expect(within(table).queryByText('Old one')).not.toBeInTheDocument();
  });

  it('shows the empty state when there are no active projects', async () => {
    renderPage(new FakeProjectClient([project({ statusCode: 'Archived' })]));
    expect(await screen.findByText('No projects to show')).toBeInTheDocument();
  });

  it('shows a failed load as an alert', async () => {
    const client = new FakeProjectClient();
    client.failOn.listProjects = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(client);
    expect(await screen.findByRole('alert')).toHaveTextContent('Forbidden');
  });

  it('shows the selected project metrics from the dashboard client', async () => {
    const dashboard = renderPage(new FakeProjectClient([project({})]), '/projects/p-1');
    const metrics = await screen.findByRole('region', { name: 'Project metrics' });
    expect(within(metrics).getByText('7')).toBeInTheDocument();
    expect(dashboard.argsOf('getProjectMetrics')[0]).toEqual(['p-1']);
  });
});

describe('ProjectsPage create', () => {
  /** Opens the New project dialog. */
  async function openCreate() {
    fireEvent.click(await screen.findByRole('button', { name: /new project/i }));
    return screen.getByRole('dialog');
  }

  it('keeps Create disabled for a blank name', async () => {
    renderPage(new FakeProjectClient([project({})]));
    const dialog = await openCreate();
    expect(within(dialog).getByRole('button', { name: 'Create project' })).toBeDisabled();
  });

  it('sends the trimmed name and a null description when blank, then closes', async () => {
    const client = new FakeProjectClient([project({})]);
    renderPage(client);
    const dialog = await openCreate();
    fireEvent.change(within(dialog).getByLabelText(/name/i), { target: { value: '  Billing  ' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create project' }));
    await waitFor(() => expect(client.argsOf('createProject')).toEqual([['Billing', null]]));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('shows the API message and keeps the dialog open when create fails', async () => {
    const client = new FakeProjectClient([project({})]);
    client.failOn.createProject = new ApiError('That name is not available. Choose a different name.', 409, 'unknown');
    renderPage(client);
    const dialog = await openCreate();
    fireEvent.change(within(dialog).getByLabelText(/name/i), { target: { value: 'Billing' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create project' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('not available');
  });
});

describe('ProjectsPage edit', () => {
  /** Opens the Edit dialog for the selected project. */
  async function openEdit(client: FakeProjectClient) {
    renderPage(client, '/projects/p-1');
    fireEvent.click(await screen.findByRole('button', { name: /edit/i }));
    return screen.getByRole('dialog');
  }

  it('pre-fills the current values and saves trimmed ones', async () => {
    const client = new FakeProjectClient([project({})]);
    const dialog = await openEdit(client);
    expect(within(dialog).getByLabelText(/name/i)).toHaveValue('Claims');
    expect(within(dialog).getByLabelText(/description/i)).toHaveValue('Claims work');
    fireEvent.change(within(dialog).getByLabelText(/name/i), { target: { value: ' Claims 2 ' } });
    fireEvent.change(within(dialog).getByLabelText(/description/i), { target: { value: '' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /save/i }));
    await waitFor(() => expect(client.argsOf('updateProject')).toEqual([['p-1', 'Claims 2', null]]));
  });

  it('says only that the name is not available on a 409, never naming a project', async () => {
    const client = new FakeProjectClient([project({})]);
    client.failOn.updateProject = new ApiError('conflict', 409, 'unknown');
    const dialog = await openEdit(client);
    fireEvent.change(within(dialog).getByLabelText(/name/i), { target: { value: 'Taken' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /save/i }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('That name is not available. Choose a different name.');
  });
});
