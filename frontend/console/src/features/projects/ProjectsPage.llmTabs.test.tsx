/**
 * File: ProjectsPage.llmTabs.test.tsx
 * Added 2026-11-12 (build-llm-provider-settings). Permission gating for the project page's two new tabs: "AI keys"
 * needs llm.settings.manage and "Usage" needs usage.view; each is absent without its permission and opens its
 * panel (`?tab=ai-keys` / `?tab=usage`) with it.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IDashboardClient } from '@/shared/api/IDashboardClient';
import { FakeLlmSettingsClient, FakeUsageClient } from '@/shared/test/fakeLlmClients';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

/** Renders the page at `url` for a user holding `codes`. */
function renderPage(codes: string[], url = '/projects/p-1') {
  const projectClient = {
    listProjects: vi.fn(async () => [{ projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' }]),
  } as unknown as IProjectClient;
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ projectClient, dashboardClient, llmSettingsClient: new FakeLlmSettingsClient(), usageClient: new FakeUsageClient() }}>
        <MemoryRouter initialEntries={[url]}>
          <Routes>
            <Route path="/projects/:projectId" element={<ProjectsPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('ProjectsPage AI keys and Usage tabs', () => {
  it('shows neither tab without the permissions', async () => {
    renderPage([]);
    await screen.findByRole('heading', { name: 'Claims' });
    expect(screen.queryByRole('tab', { name: 'AI keys' })).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Usage' })).not.toBeInTheDocument();
  });

  it('shows AI keys only with llm.settings.manage and Usage only with usage.view', async () => {
    renderPage(['llm.settings.manage']);
    await screen.findByRole('heading', { name: 'Claims' });
    expect(screen.getByRole('tab', { name: 'AI keys' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Usage' })).not.toBeInTheDocument();
  });

  it('shows Usage with usage.view', async () => {
    renderPage(['usage.view']);
    await screen.findByRole('heading', { name: 'Claims' });
    expect(screen.getByRole('tab', { name: 'Usage' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'AI keys' })).not.toBeInTheDocument();
  });

  it('opens the AI keys panel from the tab in the address', async () => {
    renderPage(['llm.settings.manage'], '/projects/p-1?tab=ai-keys');
    expect(await screen.findByRole('table', { name: 'Project provider keys' })).toBeInTheDocument();
  });

  it('opens the Usage panel from the tab in the address', async () => {
    renderPage(['usage.view'], '/projects/p-1?tab=usage');
    expect(await screen.findByRole('table', { name: 'Usage by model' })).toBeInTheDocument();
  });
});
