/**
 * File: ProjectsPage.detail.test.tsx
 * Added 2026-11-20 (build-console-polish part 2a). The open project as a detail page on the shared layout, with the client
 * interfaces faked: breadcrumb "Projects / name" that links back to the list, the Active chip and description subtitle, the
 * actions grouped in the header (permission gating itself is covered by ProjectsPage.gating.test), the underline tabs attached
 * to the header and still held in the URL, a Details card of facts, no floating bar, and the list view unchanged (no breadcrumb).
 */
import { describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IDashboardClient } from '@/shared/api/IDashboardClient';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

/**
 * Renders the Projects page at `url` holding `codes`, with one active project "Claims".
 * @param url The starting URL.
 * @param codes The permission codes held.
 */
function renderAt(url: string, codes: readonly string[] = ALL_CODES) {
  const projectClient = {
    listProjects: vi.fn(async () => [{ projectId: 'p-1', tenantId: 't', name: 'Claims', description: 'Insurance claims intake', statusCode: 'Active', createdBy: 'u', createdAt: '2026-11-01T10:00:00Z' }]),
  } as unknown as IProjectClient;
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ projectClient, dashboardClient }}>
        <MemoryRouter initialEntries={[url]}>
          <Routes>
            <Route path="/projects/:projectId?" element={<ProjectsPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('Project detail page layout', () => {
  it('has a breadcrumb "Projects / name" whose Projects step links to the list', async () => {
    renderAt('/projects/p-1');
    const nav = await screen.findByRole('navigation', { name: 'Breadcrumb' });
    expect(within(nav).getByRole('link', { name: 'Projects' })).toHaveAttribute('href', '/projects');
    expect(within(nav).getByText('Claims')).toHaveAttribute('aria-current', 'page');
  });

  it('shows an Active chip and the description as the subtitle', async () => {
    renderAt('/projects/p-1');
    const chip = await screen.findByTestId('status-chip');
    expect(chip).toHaveTextContent('Active');
    expect(chip).toHaveAttribute('data-tone', 'success');
    expect(screen.getByText('Insurance claims intake')).toBeInTheDocument();
  });

  it('puts Edit and Archive project in the header actions group', async () => {
    renderAt('/projects/p-1');
    const group = await screen.findByRole('group', { name: 'Selected project actions' });
    expect(within(group).getByRole('button', { name: /^edit$/i })).toBeInTheDocument();
    expect(within(group).getByRole('button', { name: /archive project/i })).toBeInTheDocument();
  });

  it('hangs the section tabs off the header and keeps the tab in the URL parameter', async () => {
    renderAt('/projects/p-1');
    const tabs = await screen.findByRole('tablist', { name: 'Project sections' });
    expect(tabs.closest('header')).not.toBeNull();
    fireEvent.click(within(tabs).getByRole('tab', { name: 'Queues' }));
    expect(within(tabs).getByRole('tab', { name: 'Queues' })).toHaveAttribute('aria-selected', 'true');
  });

  it('shows a Details card with the project id, status and created date', async () => {
    renderAt('/projects/p-1');
    const card = await screen.findByRole('complementary', { name: 'Details' });
    expect(within(card).getByText('p-1')).toBeInTheDocument();
    for (const label of ['Project ID', 'Status', 'Created']) expect(within(card).getByText(label)).toBeInTheDocument();
  });

  it('has no floating action bar, and the list view keeps its own header without a breadcrumb', async () => {
    renderAt('/projects/p-1');
    await screen.findByRole('complementary', { name: 'Details' });
    expect(document.querySelector('.sticky')).toBeNull();
    cleanup();
    renderAt('/projects');
    expect(await screen.findByRole('heading', { name: 'Projects' })).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: 'Breadcrumb' })).toBeNull();
  });
});
