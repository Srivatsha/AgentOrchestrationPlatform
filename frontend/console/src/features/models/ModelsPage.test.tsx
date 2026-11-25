/**
 * File: ModelsPage.test.tsx
 * Added 2026-11-12 (build-llm-provider-settings). The Configure > Models page over faked clients: it renders the
 * routing table with each fallback chain; switching the model behind an alias is one edit and one save whose PUT
 * body is the full chain; create and delete (with confirmation) work; tenant controls are hidden or disabled
 * without the Admin persona; a server 403 shows a read-only state.
 * Updated 2026-11-13: the page has Models, Keys and Usage tabs (labels; ids general|routes|usage) (`?tab=`); each test opens the tab it needs.
 */
import { describe, expect, it } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { ModelsPage } from './ModelsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ApiError } from '@/shared/api/errors';
import { FakeLlmSettingsClient, FakeUsageClient } from '@/shared/test/fakeLlmClients';

const ADMIN = ['llm.settings.manage', 'personas.manage', 'usage.view'];

/** Renders the page for a user holding `codes`, opened on `tab` (Routes unless given; empty for no ?tab=). */
function renderPage(llm: FakeLlmSettingsClient, codes: string[] = ADMIN, usage = new FakeUsageClient(), tab = 'routes') {
  render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ llmSettingsClient: llm, usageClient: usage }}>
        <MemoryRouter initialEntries={[tab ? `/?tab=${tab}` : '/']}>
          <ModelsPage />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return usage;
}

describe('ModelsPage', () => {
  it('opens on Models (the routing table) with its New route action in the header band, and switches to Keys', async () => {
    renderPage(new FakeLlmSettingsClient(), ADMIN, new FakeUsageClient(), '');
    expect(await screen.findByRole('tab', { name: 'Models', selected: true })).toBeInTheDocument();
    expect(await screen.findByRole('table', { name: 'Fallback chain for standard' })).toBeInTheDocument();
    expect(within(screen.getByRole('banner')).getByRole('button', { name: /new route/i })).toBeInTheDocument();
    expect(within(screen.getByRole('banner')).getByRole('tablist', { name: 'Model settings' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Keys' }));
    expect(screen.getByRole('checkbox', { name: 'Require project keys' })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Tenant default keys' })).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Fallback chain for standard' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /new route/i })).not.toBeInTheDocument();
  });

  it('renders each route with its fallback chain in order', async () => {
    renderPage(new FakeLlmSettingsClient());
    const table = await screen.findByRole('table', { name: 'Fallback chain for standard' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(2);
    expect(within(rows[0]).getByText('claude-model-a')).toBeInTheDocument();
    expect(within(rows[0]).getByText('$0.003')).toBeInTheDocument();
    expect(within(rows[1]).getByText('gpt-model-b')).toBeInTheDocument();
  });

  it('switches the model behind an alias with one edit and one save, sending the whole chain in a PUT', async () => {
    const llm = new FakeLlmSettingsClient();
    renderPage(llm);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit route standard' }));
    const model = document.getElementById('model-0') as HTMLInputElement;
    await userEvent.clear(model);
    await userEvent.type(model, 'claude-model-c');
    await userEvent.click(screen.getByRole('button', { name: 'Save route' }));
    await waitFor(() => expect(llm.callsOf('putRoute')).toHaveLength(1));
    expect(llm.callsOf('putRoute')[0].args).toEqual([
      'Alias',
      'standard',
      [
        { providerId: 'anthropic', modelId: 'claude-model-c', contextWindowTokens: 200000, inputPricePer1KUsd: 0.003, outputPricePer1KUsd: 0.015, enabled: true },
        { providerId: 'openai', modelId: 'gpt-model-b', contextWindowTokens: null, inputPricePer1KUsd: null, outputPricePer1KUsd: null, enabled: true },
      ],
    ]);
  });

  it('reorders and removes chain entries before saving', async () => {
    const llm = new FakeLlmSettingsClient();
    renderPage(llm);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit route standard' }));
    await userEvent.click(screen.getByRole('button', { name: 'Move entry 2 up' }));
    await userEvent.click(screen.getByRole('button', { name: 'Remove entry 2' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save route' }));
    await waitFor(() => expect(llm.callsOf('putRoute')).toHaveLength(1));
    const chain = llm.callsOf('putRoute')[0].args[2] as Array<{ modelId: string }>;
    expect(chain.map((c) => c.modelId)).toEqual(['gpt-model-b']);
  });

  it('refuses a chain with no enabled entry without sending anything', async () => {
    const llm = new FakeLlmSettingsClient();
    renderPage(llm);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit route standard' }));
    for (const box of screen.getAllByRole('checkbox', { name: 'Enabled' })) await userEvent.click(box);
    await userEvent.click(screen.getByRole('button', { name: 'Save route' }));
    expect(await screen.findByText('At least one entry must be enabled.')).toBeInTheDocument();
    expect(llm.callsOf('putRoute')).toHaveLength(0);
  });

  it('creates a route with POST', async () => {
    const llm = new FakeLlmSettingsClient();
    renderPage(llm);
    await userEvent.click(await screen.findByRole('button', { name: /new route/i }));
    await userEvent.type(screen.getByLabelText('Name'), 'fast');
    await userEvent.type(screen.getByLabelText('Model id'), 'small-model');
    await userEvent.click(screen.getByRole('button', { name: 'Create route' }));
    await waitFor(() => expect(llm.callsOf('createRoute')).toHaveLength(1));
    expect(llm.callsOf('createRoute')[0].args.slice(0, 2)).toEqual(['Alias', 'fast']);
  });

  it('asks for confirmation before deleting a route', async () => {
    const llm = new FakeLlmSettingsClient();
    renderPage(llm);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete route standard' }));
    expect(llm.callsOf('deleteRoute')).toHaveLength(0);
    const dialog = await screen.findByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(llm.callsOf('deleteRoute')).toHaveLength(1));
    expect(llm.callsOf('deleteRoute')[0].args).toEqual(['Alias', 'standard']);
  });

  it('toggles Require project keys with a PUT', async () => {
    const llm = new FakeLlmSettingsClient();
    renderPage(llm, ADMIN, new FakeUsageClient(), 'general');
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Require project keys' }));
    await waitFor(() => expect(llm.callsOf('putSettings')).toHaveLength(1));
    expect(llm.callsOf('putSettings')[0].args).toEqual([true]);
  });

  it('hides edit controls and disables tenant settings for a user without the Admin persona', async () => {
    renderPage(new FakeLlmSettingsClient(), ['llm.settings.manage']);
    await screen.findByRole('table', { name: 'Fallback chain for standard' });
    expect(screen.queryByRole('button', { name: /new route/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit route standard' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete route standard' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Keys' }));
    expect(await screen.findByRole('checkbox', { name: 'Require project keys' })).toBeDisabled();
    expect(screen.getAllByRole('note')[0]).toHaveTextContent('needs the Admin persona');
    expect(screen.queryByLabelText('anthropic API key')).not.toBeInTheDocument();
  });

  it('does not show the usage report without usage.view', async () => {
    const usage = renderPage(new FakeLlmSettingsClient(), ['llm.settings.manage', 'personas.manage']);
    await screen.findByRole('table', { name: 'Fallback chain for standard' });
    expect(screen.queryByRole('tab', { name: 'Usage' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /usage/i })).not.toBeInTheDocument();
    expect(usage.queries).toHaveLength(0);
  });

  it('shows a read-only state when the server answers 403', async () => {
    const llm = new FakeLlmSettingsClient();
    llm.failOn.listRoutes = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(llm);
    expect(await screen.findByText(/does not allow you to view the tenant routing table/i)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /new route/i })).not.toBeInTheDocument();
  });

  it('asks the usage report for project and model across the tenant', async () => {
    const usage = renderPage(new FakeLlmSettingsClient(), ADMIN, new FakeUsageClient(), 'usage');
    await waitFor(() => expect(usage.queries.length).toBeGreaterThan(0));
    expect(usage.queries[0].groupBy).toEqual(['project', 'model']);
    expect(usage.queries[0].projectId).toBeUndefined();
  });
});
