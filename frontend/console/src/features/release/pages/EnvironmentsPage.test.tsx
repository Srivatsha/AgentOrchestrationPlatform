/**
 * File: EnvironmentsPage.test.tsx
 * Component tests for Release > Environments with the client INTERFACES faked: loading, empty, error
 * and 403 states; a column per environment the server returns (named here with made-up codes to prove
 * none is hard-coded); the project filter held in the URL with an explicit "All projects"; "Load more"
 * following nextCursor; and the honest "Newer draft" marker, never "Pending approval" (condition C2).
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { EnvironmentsPage } from './EnvironmentsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { EnvironmentLiveDto, IReleaseOverviewClient, ReleaseOverviewItemDto, ReleaseOverviewPageDto } from '../api/releaseOverviewClient';

/** Shows the current URL so tests can assert the project filter is held in it. */
function LocationProbe() {
  const location = useLocation();
  return <output data-testid="url">{`${location.pathname}${location.search}`}</output>;
}

/**
 * Builds one environment state, live as v`n` unless `n` is null.
 * @param environment The environment code.
 * @param n The live version number, or null for nothing live.
 * @param over Fields to override.
 * @returns A complete environment state.
 */
function live(environment: string, n: number | null, over: Partial<EnvironmentLiveDto> = {}): EnvironmentLiveDto {
  return {
    environment,
    versionId: n === null ? null : `v-${n}`,
    versionNumber: n,
    promotedAtUtc: n === null ? null : '2026-11-05T10:00:00Z',
    promotedBy: n === null ? null : 'u-1',
    promotedByDisplayName: n === null ? null : 'Pat Promoter',
    draftAheadOfLive: false,
    ...over,
  };
}

/**
 * Builds one overview row with the given per-environment states.
 * @param name The workflow name.
 * @param environments The per-environment states.
 * @param projectId The project, or null.
 * @returns A complete overview item.
 */
function item(name: string, environments: EnvironmentLiveDto[], projectId: string | null = null): ReleaseOverviewItemDto {
  return {
    workflowId: `wf-${name}`,
    name,
    projectId,
    latestDraft: { versionId: 'd', versionNumber: 4, createdAtUtc: '2026-11-06T10:00:00Z', authorId: 'u-2', authorDisplayName: 'Dee Author' },
    environments,
  };
}

/**
 * Renders the page with a fake overview client and one project.
 * @param getOverview The fake's `getOverview`.
 * @param initialUrl The starting URL.
 * @returns The fake client, for assertions on its calls.
 */
function renderPage(getOverview: IReleaseOverviewClient['getOverview'], initialUrl = '/release/environments') {
  const releaseOverviewClient: IReleaseOverviewClient = { getOverview };
  const projectClient = {
    listProjects: vi.fn(async () => [{ projectId: 'p-1', name: 'Claims', description: null, statusCode: 'Active', createdAtUtc: '' }]),
  } as unknown as IProjectClient;
  render(
    <ClientProvider clients={{ releaseOverviewClient, projectClient }}>
      <MemoryRouter initialEntries={[initialUrl]}>
        <Routes>
          <Route
            path="*"
            element={
              <>
                <EnvironmentsPage />
                <LocationProbe />
              </>
            }
          />
        </Routes>
      </MemoryRouter>
    </ClientProvider>,
  );
  return releaseOverviewClient;
}

describe('EnvironmentsPage states', () => {
  it('shows a loading state, then the rows', async () => {
    let resolve: (p: ReleaseOverviewPageDto) => void = () => {};
    renderPage(() => new Promise((r) => (resolve = r)));
    expect(screen.getByText('Loading environments…')).toBeTruthy();
    resolve({ environments: ['Dev'], items: [item('Claims intake', [live('Dev', 2)])], nextCursor: null });
    expect(await screen.findByText('Claims intake')).toBeTruthy();
    expect(screen.queryByText('Loading environments…')).toBeNull();
  });

  it('says plainly when there are no workflows', async () => {
    renderPage(async () => ({ environments: ['Dev'], items: [], nextCursor: null }));
    expect(await screen.findByText(/No workflows yet/)).toBeTruthy();
  });

  it('shows the server error message', async () => {
    renderPage(async () => {
      throw new ApiError('Registry unavailable.', 500, 'unknown');
    });
    expect((await screen.findByRole('alert')).textContent).toBe('Registry unavailable.');
  });

  it('explains a 403 as a permission problem', async () => {
    renderPage(async () => {
      throw new ApiError('Forbidden', 403, 'forbidden');
    });
    expect((await screen.findByRole('alert')).textContent).toBe('You do not have permission to view environments.');
  });
});

describe('EnvironmentsPage table', () => {
  it('renders one column per environment the server returns, in its order, naming none itself', async () => {
    renderPage(async () => ({
      environments: ['Sandbox', 'Canary', 'Live'],
      items: [item('Claims intake', [live('Sandbox', 1), live('Canary', null), live('Live', 3)])],
      nextCursor: null,
    }));
    await screen.findByText('Claims intake');
    const headers = screen.getAllByRole('columnheader').map((h) => h.textContent);
    expect(headers).toEqual(['Workflow', 'Project', 'Latest draft', 'Sandbox', 'Canary', 'Live', 'Actions']);
    expect(screen.getByTestId('cell-Sandbox').textContent).toContain('v1');
    expect(screen.getByTestId('cell-Canary').textContent).toBe('Not live');
    expect(screen.getByTestId('cell-Live').textContent).toContain('Pat Promoter');
    expect(screen.queryByText('Staging')).toBeNull();
  });

  it('links each workflow to its release page and to its draft in Studio', async () => {
    renderPage(async () => ({ environments: ['Dev'], items: [item('Claims intake', [live('Dev', 2)])], nextCursor: null }));
    expect((await screen.findByRole('link', { name: 'Claims intake' })).getAttribute('href')).toBe('/release/workflows/wf-Claims%20intake');
    expect(screen.getByRole('link', { name: 'Open in Studio' }).getAttribute('href')).toBe('/workflow-studio?workflowId=wf-Claims%20intake');
  });

  it('marks only what the data supports as "Newer draft", and never claims a pending approval', async () => {
    renderPage(async () => ({
      environments: ['Dev', 'Prod'],
      items: [item('Claims intake', [live('Dev', 2, { draftAheadOfLive: true }), live('Prod', 1)])],
      nextCursor: null,
    }));
    await screen.findByText('Claims intake');
    expect(within(screen.getByTestId('cell-Dev')).getByText('Newer draft')).toBeTruthy();
    expect(within(screen.getByTestId('cell-Prod')).queryByText('Newer draft')).toBeNull();
    expect(document.body.textContent).not.toMatch(/pending approval/i);
  });

  it('loads the next page by its cursor and appends it', async () => {
    const getOverview = vi
      .fn<IReleaseOverviewClient['getOverview']>()
      .mockResolvedValueOnce({ environments: ['Dev'], items: [item('First', [live('Dev', 1)])], nextCursor: 'c2' })
      .mockResolvedValueOnce({ environments: ['Dev'], items: [item('Second', [live('Dev', 1)])], nextCursor: null });
    renderPage(getOverview);
    await screen.findByText('First');
    fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
    expect(await screen.findByText('Second')).toBeTruthy();
    expect(getOverview.mock.calls[1][0]).toMatchObject({ cursor: 'c2' });
    expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
  });
});

describe('EnvironmentsPage project filter', () => {
  it('offers an explicit All projects, sends the chosen project to the server, and holds it in the URL', async () => {
    const getOverview = vi.fn<IReleaseOverviewClient['getOverview']>(async () => ({ environments: ['Dev'], items: [item('Claims intake', [live('Dev', 1)], 'p-1')], nextCursor: null }));
    renderPage(getOverview);
    await screen.findByText('Claims intake');
    const select = screen.getByLabelText('Project') as HTMLSelectElement;
    expect(within(select).getByRole('option', { name: 'All projects' })).toBeTruthy();
    expect(getOverview.mock.calls[0][0]).toMatchObject({ projectId: null });

    fireEvent.change(select, { target: { value: 'p-1' } });
    await waitFor(() => expect(getOverview.mock.calls.at(-1)![0]).toMatchObject({ projectId: 'p-1' }));
    expect(screen.getByTestId('url').textContent).toBe('/release/environments?projectId=p-1');

    fireEvent.change(select, { target: { value: '' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).toBe('/release/environments'));
  });

  it('restores the filter from the URL', async () => {
    const getOverview = vi.fn<IReleaseOverviewClient['getOverview']>(async () => ({ environments: ['Dev'], items: [], nextCursor: null }));
    renderPage(getOverview, '/release/environments?projectId=p-1');
    expect(await screen.findByText(/No workflows in this project/)).toBeTruthy();
    expect(getOverview.mock.calls[0][0]).toMatchObject({ projectId: 'p-1' });
  });
});

describe('EnvironmentsPage same-named workflows', () => {
  it('shows the server-provided project name beside each workflow in All projects', async () => {
    renderPage(async () => ({
      environments: ['Dev'],
      items: [
        { ...item('Intake', [live('Dev', 1)], 'p-9'), workflowId: 'wf-a', projectName: 'Underwriting' },
        { ...item('Intake', [live('Dev', 1)], 'p-1'), workflowId: 'wf-b', projectName: 'Claims' },
      ],
      nextCursor: null,
    }));
    expect(await screen.findByRole('cell', { name: 'Underwriting' })).toBeTruthy();
    expect(screen.getByRole('cell', { name: 'Claims' })).toBeTruthy();
    expect(screen.getAllByRole('link', { name: 'Intake' })).toHaveLength(2);
  });
});
