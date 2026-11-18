/**
 * File: ProjectAiKeysTab.test.tsx
 * Added 2026-11-12 (build-llm-provider-settings). The project "AI keys" tab: it shows only Set / Not set, the
 * last 4 characters and the changed date; a typed key goes only into the client call, is gone from the DOM after
 * submit, and is never logged or stored; storage-not-configured (listed or refused with 409) disables or explains;
 * permission gating and 403 are graceful. The key here is an obvious fake.
 */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { ProjectAiKeysTab } from './ProjectAiKeysTab';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ApiError } from '@/shared/api/errors';
import { KeyStorageNotConfiguredError } from '@/shared/api/ILlmSettingsClient';
import { FakeLlmSettingsClient } from '@/shared/test/fakeLlmClients';
import panelSrc from './ProviderKeysPanel.tsx?raw';
import clientSrc from '@/shared/api/HttpLlmSettingsClient.ts?raw';

const FAKE_KEY = 'sk-test-FAKE-0123456789abcdef';
const PROJECT = '22222222-2222-2222-2222-222222222222';

/** Renders the tab for a user holding `codes`. */
function renderTab(llm: FakeLlmSettingsClient, codes: string[] = ['llm.settings.manage']) {
  return render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ llmSettingsClient: llm }}>
        <MemoryRouter>
          <ProjectAiKeysTab projectId={PROJECT} />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

/** Every text and input value currently in the document, to prove a secret is absent. */
function everythingVisible(): string {
  const values = Array.from(document.querySelectorAll('input')).map((i) => (i as HTMLInputElement).value);
  return `${document.body.textContent}|${document.body.innerHTML}|${values.join('|')}`;
}

afterEach(() => vi.restoreAllMocks());

describe('ProjectAiKeysTab', () => {
  it('shows Set / Not set, the last 4 characters and the changed date, never a key', async () => {
    renderTab(new FakeLlmSettingsClient());
    const table = await screen.findByRole('table', { name: 'Project provider keys' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(within(rows[0]).getByText('Set')).toBeInTheDocument();
    expect(within(rows[0]).getByText('…wxyz')).toBeInTheDocument();
    expect(within(rows[0]).getByText(new Date('2026-11-10T09:30:00Z').toLocaleString())).toBeInTheDocument();
    expect(within(rows[0]).getByText('Encrypted')).toBeInTheDocument();
    expect(within(rows[1]).getByText('Not set')).toBeInTheDocument();
  });

  it('uses a password field with no reveal or copy control', async () => {
    renderTab(new FakeLlmSettingsClient());
    const field = await screen.findByLabelText('openai API key');
    expect(field).toHaveAttribute('type', 'password');
    expect(field).toHaveAttribute('autocomplete', 'new-password');
    expect(screen.queryByRole('button', { name: /show|reveal|copy/i })).not.toBeInTheDocument();
  });

  it('sends the typed key only to the client, then leaves it nowhere in the DOM, and shows the new last 4', async () => {
    const llm = new FakeLlmSettingsClient();
    const log = vi.spyOn(console, 'log');
    const error = vi.spyOn(console, 'error');
    const warn = vi.spyOn(console, 'warn');
    renderTab(llm);
    const field = await screen.findByLabelText('openai API key');
    await userEvent.type(field, FAKE_KEY);
    await userEvent.click(screen.getByRole('button', { name: 'Set key' }));
    await waitFor(() => expect(llm.callsOf('setProjectKey')).toHaveLength(1));
    expect(llm.callsOf('setProjectKey')[0].args).toEqual([PROJECT, 'openai', FAKE_KEY]);
    expect(await screen.findByText(/cannot be viewed again/)).toBeInTheDocument();
    expect(screen.getByText('…cdef')).toBeInTheDocument();
    expect(everythingVisible()).not.toContain(FAKE_KEY);
    expect((screen.getByLabelText('openai API key') as HTMLInputElement).value).toBe('');
    // The key is the only secret in any call the client received and nothing was logged or stored.
    expect(JSON.stringify(llm.calls.filter((c) => c.method !== 'setProjectKey'))).not.toContain(FAKE_KEY);
    for (const spy of [log, error, warn]) expect(JSON.stringify(spy.mock.calls)).not.toContain(FAKE_KEY);
    expect(JSON.stringify({ ...localStorage })).not.toContain(FAKE_KEY);
    expect(JSON.stringify({ ...sessionStorage })).not.toContain(FAKE_KEY);
    expect(window.location.href).not.toContain(FAKE_KEY);
  });

  it('rejects a key of the wrong shape without sending it or repeating it', async () => {
    const llm = new FakeLlmSettingsClient();
    renderTab(llm);
    await userEvent.type(await screen.findByLabelText('openai API key'), 'sk-short');
    await userEvent.click(screen.getByRole('button', { name: 'Set key' }));
    expect(await screen.findByText(/between 16 and 512 characters/)).toBeInTheDocument();
    expect(llm.callsOf('setProjectKey')).toHaveLength(0);
    expect(document.body.textContent).not.toContain('sk-short');
  });

  it('does not repeat the key when the save fails', async () => {
    const llm = new FakeLlmSettingsClient();
    llm.failOn.setProjectKey = new ApiError('Invalid key', 400, 'validation');
    renderTab(llm);
    await userEvent.type(await screen.findByLabelText('openai API key'), FAKE_KEY);
    await userEvent.click(screen.getByRole('button', { name: 'Set key' }));
    expect(await screen.findByText(/Could not save the openai key: Invalid key/)).toBeInTheDocument();
    expect(everythingVisible()).not.toContain(FAKE_KEY);
  });

  it('explains and disables setting when storage is not configured', async () => {
    renderTab(new FakeLlmSettingsClient({ projectKeys: { storageConfigured: false, keys: [{ providerId: 'openai', isSet: false, last4: null, updatedAt: null, updatedByUserId: null, storageKind: null }] } }));
    expect(await screen.findByText('Key storage is not configured')).toBeInTheDocument();
    expect(screen.getByLabelText('openai API key')).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Set key' })).toBeDisabled();
    expect(screen.getAllByRole('link', { name: /read how|how keys work/i })[0]).toHaveAttribute('href', '/help/models#provider-keys');
  });

  it('shows the storage note when the server refuses with 409', async () => {
    const llm = new FakeLlmSettingsClient();
    llm.failOn.setProjectKey = new KeyStorageNotConfiguredError();
    renderTab(llm);
    await userEvent.type(await screen.findByLabelText('openai API key'), FAKE_KEY);
    await userEvent.click(screen.getByRole('button', { name: 'Set key' }));
    expect(await screen.findByText('Key storage is not configured')).toBeInTheDocument();
    expect(screen.getByLabelText('openai API key')).toBeDisabled();
    expect(everythingVisible()).not.toContain(FAKE_KEY);
  });

  it('deletes a key only after confirmation', async () => {
    const llm = new FakeLlmSettingsClient();
    renderTab(llm);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete anthropic key' }));
    expect(llm.callsOf('deleteProjectKey')).toHaveLength(0);
    await userEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(llm.callsOf('deleteProjectKey')).toHaveLength(1));
    expect(llm.callsOf('deleteProjectKey')[0].args).toEqual([PROJECT, 'anthropic']);
    await waitFor(() => expect(screen.getAllByText('Not set')).toHaveLength(2));
  });

  it('is read-only without llm.settings.manage: no key fields', async () => {
    renderTab(new FakeLlmSettingsClient(), []);
    await screen.findByRole('table', { name: 'Project provider keys' });
    expect(screen.queryByLabelText('openai API key')).not.toBeInTheDocument();
    expect(screen.getByRole('note')).toHaveTextContent('do not allow changing');
  });

  it('shows a graceful state on 403', async () => {
    const llm = new FakeLlmSettingsClient();
    llm.failOn.listProjectKeys = new ApiError('Forbidden', 403, 'forbidden');
    renderTab(llm);
    expect(await screen.findByText(/Only an Admin or an owner of this project/)).toBeInTheDocument();
  });

  it('keeps the key out of console calls, storage and URLs by construction', () => {
    expect(panelSrc).not.toMatch(/console\.|localStorage|sessionStorage/);
    expect(clientSrc).not.toMatch(/console\.|localStorage|sessionStorage/);
    // The key reaches the request only as the JSON body, never in a path or query string.
    expect(clientSrc).toMatch(/body: \{ apiKey \}/);
    expect(clientSrc).not.toMatch(/\?[^'`]*apiKey|\$\{apiKey\}/);
  });
});
