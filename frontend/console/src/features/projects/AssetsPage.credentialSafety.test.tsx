/**
 * File: AssetsPage.credentialSafety.test.tsx
 * Added by build-console-module-tests. The credential-safety test the Console modules brief asks for,
 * over three surfaces at once with `IAssetClient` faked (never the network):
 *  1. Rendered output: a Credential row, and a secret Text row, never put a secret in the DOM (text or
 *     input values) at list time, while editing, or after saving.
 *  2. Payloads: a Credential write carries only the pointer (target type and scope), never a value; a
 *     secret Text write carries the typed value only to `upsertValue`, only once, and nothing else does.
 *  3. Console logs: nothing the page does ever logs the secret (every console method is spied).
 * A final group greps the Assets module source for console calls and for a value field on the credential request.
 * The canary strings below are unique so any leak anywhere is found by a plain substring search.
 */
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi, type MockInstance } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { AssetsPage } from './AssetsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { FakeAssetClient } from '@/shared/test/fakeClients';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import assetsPageSrc from './AssetsPage.tsx?raw';
import assetValidationSrc from './assetValidation.ts?raw';
import useAssetsSrc from '@/features/studio/hooks/useAssets.ts?raw';
import httpAssetClientSrc from '@/shared/api/HttpAssetClient.ts?raw';
import iAssetClientSrc from '@/shared/api/IAssetClient.ts?raw';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

/** The secret a user types; must never appear in output, in any payload but its own write, or in a log. */
const TYPED_SECRET = 'CANARY-typed-secret-7f3a9c21';

const CREDENTIAL_ROW: AssetSummary = {
  name: 'sf',
  projectId: null,
  assetTypeName: 'Credential',
  valuePreview: null,
  credentialTargetType: 'Salesforce',
  credentialScopeName: 'read-only',
  updatedAt: '2026-11-07T00:00:00Z',
};

const SECRET_ROW: AssetSummary = {
  name: 'hook',
  projectId: null,
  assetTypeName: 'Text',
  valuePreview: null,
  isSecret: true,
  valueWithheld: true,
  credentialTargetType: null,
  credentialScopeName: null,
  updatedAt: '2026-11-07T00:00:00Z',
};

/** Everything a user could read or copy from the page: text content plus every input/textarea value. */
function visibleSurface(): string {
  const values = Array.from(document.querySelectorAll('input, textarea, select')).map((el) => (el as HTMLInputElement).value);
  return `${document.body.textContent ?? ''}\n${values.join('\n')}`;
}

/** Renders the page over a recording fake. */
function renderPage(client: FakeAssetClient) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ assetClient: client }}>
          <AssetsPage projectId={null} />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('AssetsPage credential safety (rendered output, payloads, console logs)', () => {
  let spies: MockInstance[];

  beforeEach(() => {
    spies = (['log', 'info', 'warn', 'error', 'debug'] as const).map((m) => vi.spyOn(console, m).mockImplementation(() => undefined));
  });

  afterEach(() => {
    spies.forEach((s) => s.mockRestore());
  });

  /** Asserts no console method was ever called with the secret anywhere in its arguments. */
  function expectNoSecretLogged() {
    const logged = JSON.stringify(spies.flatMap((s) => s.mock.calls.map((c) => c.map((a) => String(a)))));
    expect(logged).not.toContain(TYPED_SECRET);
  }

  it('a Credential write sends only the pointer, and the row and its edit form show no value', async () => {
    const client = new FakeAssetClient([CREDENTIAL_ROW]);
    renderPage(client);
    await screen.findByText('sf');
    expect(visibleSurface()).toContain('Salesforce/read-only (never shown)');

    fireEvent.click(screen.getByRole('button', { name: 'Edit sf' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).queryByLabelText('Value')).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('textbox', { name: /secret|password|token|value/i })).not.toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Credential scope name'), { target: { value: 'write' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(client.argsOf('upsertCredentialPointer')).toHaveLength(1));
    // Payload: exactly name, scope, target, scope name, createOnly - five fields, no value among them.
    expect(client.argsOf('upsertCredentialPointer')[0]).toEqual(['sf', null, 'Salesforce', 'write', false]);
    expect(client.argsOf('upsertValue')).toHaveLength(0);
    expectNoSecretLogged();
  });

  it('a typed secret goes only to its own upsertValue call and is gone from the page and the logs afterwards', async () => {
    const client = new FakeAssetClient([SECRET_ROW]);
    renderPage(client);
    await screen.findByText('hook');
    expect(visibleSurface()).toContain('Secret value hidden');

    fireEvent.click(screen.getByRole('button', { name: /new asset/i }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'token' } });
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'Text' } });
    fireEvent.click(screen.getByLabelText('Secret'));
    const input = screen.getByLabelText('Value') as HTMLInputElement;
    expect(input.type).toBe('password');
    fireEvent.change(input, { target: { value: TYPED_SECRET } });
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));

    await waitFor(() => expect(client.argsOf('upsertValue')).toHaveLength(1));
    // The secret is sent exactly once, in the value position, flagged secret.
    expect(client.argsOf('upsertValue')[0]).toEqual(['token', null, 'Text', TYPED_SECRET, true, true]);
    // No other call carries it.
    const others = JSON.stringify(client.calls.filter((c) => c.method !== 'upsertValue'));
    expect(others).not.toContain(TYPED_SECRET);
    // After the dialog closes the secret is nowhere a user could read or copy it.
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(visibleSurface()).not.toContain(TYPED_SECRET);
    expectNoSecretLogged();
  });

  it('editing a stored secret never prefills it, and a failed save does not echo it into the page or the logs', async () => {
    const client = new FakeAssetClient([{ ...SECRET_ROW, valuePreview: null }]);
    client.failOn.upsertValue = new Error(`server refused ${TYPED_SECRET.length} chars`);
    renderPage(client);
    await screen.findByText('hook');
    fireEvent.click(screen.getByRole('button', { name: 'Edit hook' }));
    const dialog = screen.getByRole('dialog');
    const input = within(dialog).getByLabelText('Value') as HTMLInputElement;
    expect(input.value).toBe('');
    fireEvent.change(input, { target: { value: TYPED_SECRET } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.argsOf('upsertValue')).toHaveLength(1));
    await waitFor(() => expect(within(dialog).getByRole('alert')).toBeInTheDocument());
    expect(within(dialog).getByRole('alert').textContent).not.toContain(TYPED_SECRET);
    expectNoSecretLogged();
  });
});

describe('Assets module source never logs and never builds a credential value field', () => {
  const FILES: [string, string][] = [
    ['AssetsPage.tsx', assetsPageSrc],
    ['assetValidation.ts', assetValidationSrc],
    ['useAssets.ts', useAssetsSrc],
    ['HttpAssetClient.ts', httpAssetClientSrc],
    ['IAssetClient.ts', iAssetClientSrc],
  ];

  it('has no console call in any Assets module file', () => {
    for (const [f, src] of FILES) {
      expect(src, f).not.toMatch(/\bconsole\s*\./);
    }
  });

  it('the credential pointer request body names no value field', () => {
    const src = httpAssetClientSrc;
    const start = src.indexOf('upsertCredentialPointer(');
    const body = src.slice(start, src.indexOf('}', src.indexOf('body:', start)));
    expect(body).toContain("assetTypeName: 'Credential'");
    expect(body).not.toMatch(/textValue|\bvalue\b|secret|password|token/i);
  });
});
