/**
 * File: ProviderKeysPanel.vaultRefusal.test.tsx
 * Added 2026-11-14 (build-opentelemetry follow-up 6). A key DELETE or replace (PUT) refused with 409
 * `KeyStorageNotConfigured` shows FIXED copy only. Uses the real HTTP client against MSW so the whole path is
 * covered. The 409 body carries a fake Vault path and a fake token in `detail`; neither may ever be rendered.
 */
import { describe, expect, it } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { http, HttpResponse } from 'msw';
import { mockServer } from '@/shared/api/mocks/server';
import { ProviderKeysPanel, VAULT_DELETE_REFUSED, VAULT_REPLACE_REFUSED, type KeyScope } from './ProviderKeysPanel';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { HttpLlmSettingsClient } from '@/shared/api/HttpLlmSettingsClient';

const PROJECT = '22222222-2222-2222-2222-222222222222';
const FAKE_KEY = 'sk-test-FAKE-0123456789abcdef';
const VAULT_PATH = 'kv/data/tenants/t-1/llm/anthropic';
const TOKEN = 'hvs.FAKE-token-abcdef0123456789';

const setKey = { providerId: 'anthropic', isSet: true, last4: 'wxyz', updatedAt: '2026-11-10T09:30:00Z', updatedByUserId: 'u1', storageKind: 'Vault' };
const list = { storageConfigured: true, keys: [setKey] };
const conflict = () =>
  HttpResponse.json(
    {
      title: 'Provider key storage is not available on this server.',
      status: 409,
      detail: `KeyStorageNotConfigured: ${VAULT_PATH} failed with token ${TOKEN}`,
      category: 'KeyStorageNotConfigured',
    },
    { status: 409 },
  );

/** Renders the panel for a scope against the MSW-backed client. */
function renderPanel(scope: KeyScope) {
  return render(
    <AuthContextTestHarness session={null} permissions={['llm.settings.manage']}>
      <ClientProvider clients={{ llmSettingsClient: new HttpLlmSettingsClient() }}>
        <MemoryRouter>
          <ProviderKeysPanel scope={scope} canChange />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

/** Asserts nothing from the server body is on the page. */
function expectNoLeak() {
  const all = `${document.body.textContent}|${document.body.innerHTML}`;
  for (const s of [VAULT_PATH, TOKEN, 'KeyStorageNotConfigured', 'not available on this server', FAKE_KEY]) expect(all).not.toContain(s);
}

describe.each([
  ['tenant', { kind: 'tenant' } as KeyScope, '/api/v1/llm/provider-keys', '/api/v1/llm/provider-keys/:providerId'],
  ['project', { kind: 'project', projectId: PROJECT } as KeyScope, `/api/v1/projects/${PROJECT}/llm/provider-keys`, '/api/v1/projects/:projectId/llm/provider-keys/:providerId'],
])('%s key panel, 409 KeyStorageNotConfigured', (_name, scope, listPath, itemPath) => {
  it('shows only the fixed delete copy', async () => {
    mockServer.use(http.get(listPath, () => HttpResponse.json(list)), http.delete(itemPath, conflict));
    renderPanel(scope);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete anthropic key' }));
    await userEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText(VAULT_DELETE_REFUSED)).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent(VAULT_DELETE_REFUSED);
    expectNoLeak();
  });

  it('shows only the fixed replace copy', async () => {
    mockServer.use(http.get(listPath, () => HttpResponse.json(list)), http.put(itemPath, conflict));
    renderPanel(scope);
    await userEvent.type(await screen.findByLabelText('anthropic API key'), FAKE_KEY);
    await userEvent.click(screen.getByRole('button', { name: 'Replace' }));
    expect(await screen.findByText(VAULT_REPLACE_REFUSED)).toBeInTheDocument();
    expectNoLeak();
  });
});
