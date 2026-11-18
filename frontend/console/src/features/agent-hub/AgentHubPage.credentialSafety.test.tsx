/**
 * File: AgentHubPage.credentialSafety.test.tsx
 * Added 2026-11-13 (build-library-console), in the style of AssetsPage.credentialSafety.test.tsx. No Agent Hub page
 * shows a credential value. A tool carries only a credential target type and a scope NAME. Three checks, with the
 * tool client faked:
 *  1. Rendered output: a tool that has credential names, whose server response ALSO carries stray secret-looking
 *     fields (a canary a buggy server might leak), shows the names and never the canary: in the editor, the
 *     tools table, the version history, the diff, or any input value.
 *  2. Payloads: saving sends exactly the six draft fields; the stray fields are never forwarded.
 *  3. Source: the tool client types and the Agent Hub files have no value, secret, password or token field and no console call.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi, type MockInstance } from 'vitest';
import { PERMISSIONS } from '../auth/permissions';
import { ToolEditor } from '../components/agenthub/ToolEditor';
import { ToolsTab } from '../components/agenthub/ToolsTab';
import { TOOL_ID, TOOL_SUMMARY, TOOL_V2, fakeConnectorClient, fakeToolClient, renderHub, toolVersion } from '../test/agentHubFixtures';
import toolClientSrc from '../api/IToolCatalogClient.ts?raw';
import httpToolClientSrc from '../api/HttpToolCatalogClient.ts?raw';
import toolEditorSrc from '../components/agenthub/ToolEditor.tsx?raw';
import toolsTabSrc from '../components/agenthub/ToolsTab.tsx?raw';
import agentEditorSrc from '../components/agenthub/AgentEditor.tsx?raw';
import agentsTabSrc from '../components/agenthub/AgentsTab.tsx?raw';
import hubPageSrc from './AgentHubPage.tsx?raw';

/** A value that must never appear anywhere a user could read or copy it. */
const CANARY = 'CANARY-credential-value-5b1d90e7';

/** What the user could read or copy: all text plus every input, textarea and select value. */
function visibleSurface(): string {
  const values = Array.from(document.querySelectorAll('input, textarea, select')).map((el) => (el as HTMLInputElement).value);
  return `${document.body.textContent ?? ''}\n${values.join('\n')}`;
}

/** Adds stray secret-looking fields to an object, as a misbehaving server might. */
function leaky<T extends object>(o: T): T {
  return { ...o, credentialValue: CANARY, secret: CANARY, password: CANARY, token: CANARY };
}

/** A tool client whose responses carry the stray canary fields. */
function leakyClient() {
  const credentialed = toolVersion({ sideEffect: 'Write', credentialTargetType: 'Salesforce', credentialScopeName: 'orders-write' });
  const draft = toolVersion({ toolVersionId: TOOL_V2, versionNumber: 2, status: 'Draft', publishedAt: null, rowVersion: 'B2', sideEffect: 'Write', credentialTargetType: 'Salesforce', credentialScopeName: 'orders-read' });
  const summary = leaky({ ...TOOL_SUMMARY, draftVersionId: TOOL_V2, latestVersionNumber: 2 });
  return fakeToolClient({
    listTools: vi.fn().mockResolvedValue([summary]),
    listToolsPage: vi.fn().mockResolvedValue({ items: [summary], totalCount: 1 }),
    getTool: vi.fn().mockResolvedValue({ tool: summary, versions: [leaky(credentialed), leaky(draft)] }),
  });
}

describe('Agent Hub credential safety', () => {
  let spies: MockInstance[];
  beforeEach(() => {
    spies = (['log', 'info', 'warn', 'error', 'debug'] as const).map((m) => vi.spyOn(console, m).mockImplementation(() => undefined));
  });
  afterEach(() => spies.forEach((s) => s.mockRestore()));

  it('the tool editor shows credential names, never a value, and no secret-like input exists', async () => {
    renderHub(<ToolEditor toolId={TOOL_ID} onBack={() => {}} />, {
      codes: [PERMISSIONS.agentsView, PERMISSIONS.toolsManage, PERMISSIONS.toolsPublish],
      clients: { toolCatalogClient: leakyClient(), connectorCatalogClient: fakeConnectorClient() },
    });
    await screen.findByRole('heading', { name: 'lookup_order' });
    const surface = visibleSurface();
    expect(surface).toContain('Salesforce');
    expect(surface).toContain('orders-read');
    expect(surface).toContain('orders-write');
    expect(surface).not.toContain(CANARY);
    expect(document.querySelector('input[type="password"]')).toBeNull();
    expect(screen.queryByLabelText(/secret|password|token|credential value/i)).not.toBeInTheDocument();
    expect(screen.getByLabelText('Credential scope name').getAttribute('type') ?? 'text').not.toBe('password');
  });

  it('the tools table and where-used show no value', async () => {
    renderHub(<ToolsTab projectId={null} onOpen={() => {}} />, { codes: [PERMISSIONS.agentsView], clients: { toolCatalogClient: leakyClient() } });
    await screen.findByRole('table', { name: 'Tools' });
    fireEvent.click(screen.getByRole('button', { name: 'Where lookup_order is used' }));
    await screen.findByRole('dialog');
    expect(visibleSurface()).not.toContain(CANARY);
  });

  it('saving sends exactly the six draft fields and none of the stray ones', async () => {
    const client = leakyClient();
    renderHub(<ToolEditor toolId={TOOL_ID} onBack={() => {}} />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.toolsManage], clients: { toolCatalogClient: client, connectorCatalogClient: fakeConnectorClient() } });
    fireEvent.change(await screen.findByLabelText('Credential scope name'), { target: { value: 'orders-read2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveToolDraft).toHaveBeenCalledTimes(1));
    const payload = client.saveToolDraft.mock.calls[0][1] as Record<string, unknown>;
    expect(Object.keys(payload).sort()).toEqual(['connectorType', 'credentialScopeName', 'credentialTargetType', 'inputSchemaJson', 'operationConfigJson', 'sideEffect']);
    expect(JSON.stringify(client.saveToolDraft.mock.calls)).not.toContain(CANARY);
    expect(JSON.stringify(spies.flatMap((s) => s.mock.calls.map((c) => c.map((a) => String(a)))))).not.toContain(CANARY);
  });
});

describe('Agent Hub source has no credential value field and no console call', () => {
  const FILES: [string, string][] = [
    ['IToolCatalogClient.ts', toolClientSrc],
    ['HttpToolCatalogClient.ts', httpToolClientSrc],
    ['ToolEditor.tsx', toolEditorSrc],
    ['ToolsTab.tsx', toolsTabSrc],
    ['AgentEditor.tsx', agentEditorSrc],
    ['AgentsTab.tsx', agentsTabSrc],
    ['AgentHubPage.tsx', hubPageSrc],
  ];

  it('has no console call in any Agent Hub file', () => {
    for (const [name, src] of FILES) expect(src, name).not.toMatch(/\bconsole\s*\./);
  });

  it('names no value, secret, password or token field in the tool client types or request bodies', () => {
    for (const src of [toolClientSrc, httpToolClientSrc]) {
      const code = src.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
      expect(code).not.toMatch(/credentialValue|secretValue|\bsecret\b|password|\btoken\b/i);
    }
  });

  it('the tool editor has no password input and no input labelled as a value', () => {
    const code = toolEditorSrc.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
    expect(code).not.toMatch(/type="password"/);
    expect(code).not.toMatch(/Credential value|Secret value/i);
  });
});
