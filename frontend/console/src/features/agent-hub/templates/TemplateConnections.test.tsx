/**
 * File: TemplateConnections.test.tsx
 * Added 2026-11-25 (build-starter-agents phase 2). Component tests for the connection templates in the Use template dialog and the
 * preview, with the template, connections, assets and LLM clients faked (never the network): the picker appears only for a template
 * with connection tools, min and max are enforced before anything is sent, the request carries the connection ids and the Credential
 * asset NAME, the new error codes map to plain sentences, and the preview shows what the template needs and its example input.
 */
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import type { AgentTemplateDetail, AgentTemplateSummary } from '@/shared/api/IAgentTemplateClient';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { TemplatesTab } from './TemplatesTab';
import { connectionNeedText } from './TemplatePreview';
import { describeUseFailure } from './templateErrors';
import { connectionMatchesEngine, usableConnections, validateConnectionChoice } from './TemplateConnectionPicker';

/** Builds a template summary. */
function summary(over: Partial<AgentTemplateSummary>): AgentTemplateSummary {
  return { templateId: 'validator', templateVersion: 1, name: 'Validator', description: 'd', category: 'Checks', status: 'Available', requiredEngines: [], missingEngines: [], toolNames: [], inputSummary: [], outputSummary: [], connectionTools: null, ...over };
}

const FETCHER = summary({ templateId: 'data-fetcher', name: 'Data Fetcher', requiredEngines: ['Relational'], connectionTools: { engine: 'Relational', minConnections: 1, maxConnections: 2, allRead: true, operations: [], secureTextOptional: false } });
const NAVIGATOR = summary({ templateId: 'web-navigator', name: 'Web Navigator', requiredEngines: ['Browser'], connectionTools: { engine: 'Browser', minConnections: 1, maxConnections: 1, allRead: false, operations: ['open'], secureTextOptional: true } });
const VALIDATOR = summary({});

/** Builds a detail for a summary. */
function detail(s: AgentTemplateSummary, example: string | null = null): AgentTemplateDetail {
  return { summary: s, purpose: 'Purpose text.', instructions: 'Do it.', inputSchemaJson: '{}', outputSchemaJson: '{}', limits: { maxIterations: 6, maxContextTokens: 12000, maxToolCallsPerResponse: 4, maxToolCallsPerNode: 12 }, suggestedModelAlias: 'standard', tools: [], exampleInputJson: example };
}

/** Builds a connection summary. */
function conn(id: string, name: string, typeKey: string, over: Record<string, unknown> = {}) {
  return { connectionId: id, definitionId: 'd', definitionKey: 'k', name, description: '', activeRevisionId: 'r', createdAt: '', isArchived: false, rowVersion: '', typeKey, ...over };
}

const CONNECTIONS = [conn('c1', 'DemoLabErp', 'sql-server'), conn('c2', 'Second DB', 'sql-server'), conn('c3', 'Third DB', 'sql-server'), conn('b1', 'Supplier portal', 'browser'), conn('x1', 'Archived DB', 'sql-server', { isArchived: true }), conn('r1', 'Some API', 'rest-api')];

const ASSETS = [
  { name: 'portal-login', projectId: null, assetTypeName: 'Credential', valuePreview: null, credentialTargetType: null, credentialScopeName: null, updatedAt: '' },
  { name: 'other-project-login', projectId: 'p-other', assetTypeName: 'Credential', valuePreview: null, credentialTargetType: null, credentialScopeName: null, updatedAt: '' },
  { name: 'note', projectId: null, assetTypeName: 'Text', valuePreview: 'x', credentialTargetType: null, credentialScopeName: null, updatedAt: '' },
];

/** Mounts the tab with the fakes and returns the template client's use mock. */
function mount(useTemplate = vi.fn().mockResolvedValue({ agentId: 'a1', draftVersionId: 'dv', templateId: 'data-fetcher', templateVersion: 1, tools: [{ toolName: 'read_po', toolId: 't1', toolVersionId: 'tv1', outcome: 'Created', pinned: false, connectionId: 'c1' }], nextSteps: ['Publish the tools.'] })) {
  const agentTemplateClient = {
    listTemplates: vi.fn().mockResolvedValue([FETCHER, NAVIGATOR, VALIDATOR]),
    getTemplate: vi.fn().mockImplementation(async (id: string) => (id === 'data-fetcher' ? detail(FETCHER, '{"request":"Find purchase order PO-100001"}') : id === 'web-navigator' ? detail(NAVIGATOR) : detail(VALIDATOR))),
    useTemplate,
  };
  const llm = { listRoutes: vi.fn().mockResolvedValue({ routes: [{ routeKind: 'Alias', routeKey: 'standard', chain: [], updatedAt: '', updatedByUserId: null }], knownProviders: [] }) };
  renderHub(<TemplatesTab />, {
    codes: [PERMISSIONS.agentsView, PERMISSIONS.agentsManage],
    clients: { agentTemplateClient, llmSettingsClient: llm as never, connectionsClient: { listConnections: vi.fn().mockResolvedValue(CONNECTIONS) } as never, assetClient: { listAssets: vi.fn().mockResolvedValue(ASSETS) } as never },
  });
  return useTemplate;
}

/** Opens the Use dialog of a template and picks the alias. */
async function openUse(name: string) {
  await userEvent.click(await screen.findByRole('button', { name: `Use ${name}` }));
  const dialog = await screen.findByRole('dialog');
  await userEvent.selectOptions(await within(dialog).findByLabelText('Model alias'), 'standard');
  return dialog;
}

describe('connection picker', () => {
  it('appears only for a template with connection tools', async () => {
    mount();
    const validator = await openUse('Validator');
    expect(within(validator).queryByTestId('template-connections')).not.toBeInTheDocument();
  });

  it('lists only usable connections of the engine and enforces min before sending', async () => {
    const use = mount();
    const dialog = await openUse('Data Fetcher');
    const group = await within(dialog).findByTestId('template-connections');
    const boxes = await within(group).findAllByRole('checkbox');
    expect(boxes.map((b) => b.parentElement?.textContent)).toEqual(['DemoLabErp', 'Second DB', 'Third DB']);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await within(dialog).findByText('Choose at least 1 Relational connection.')).toBeInTheDocument();
    expect(use).not.toHaveBeenCalled();
  });

  it('stops at the maximum and sends the chosen ids', async () => {
    const use = mount();
    const dialog = await openUse('Data Fetcher');
    await userEvent.click(await within(dialog).findByRole('checkbox', { name: 'DemoLabErp' }));
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Second DB' }));
    expect(within(dialog).getByRole('checkbox', { name: 'Third DB' })).toBeDisabled();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    await waitFor(() => expect(use).toHaveBeenCalled());
    const body = use.mock.calls[0][1];
    expect(body.connectionIds).toEqual(['c1', 'c2']);
    expect(body).not.toHaveProperty('credentialAsset');
    expect(await screen.findByText('on DemoLabErp')).toBeInTheDocument();
  });

  it('uses a single select for Web Navigator and sends the Credential asset name', async () => {
    const use = mount();
    const dialog = await openUse('Web Navigator');
    const select = await within(dialog).findByLabelText('Connection');
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose a connection…', 'Supplier portal']);
    const asset = within(dialog).getByLabelText('Credential asset (optional)');
    expect(within(asset).getAllByRole('option').map((o) => o.textContent)).toEqual(['None (no sign-in tools)', 'portal-login (shared)']);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await within(dialog).findByText('Choose at least 1 Browser connection.')).toBeInTheDocument();
    await userEvent.selectOptions(select, 'b1');
    await userEvent.selectOptions(asset, 'portal-login');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    await waitFor(() => expect(use).toHaveBeenCalled());
    expect(use.mock.calls[0][1]).toMatchObject({ connectionIds: ['b1'], credentialAsset: 'portal-login' });
  });

  it('shows a server refusal in the dialog', async () => {
    mount(vi.fn().mockRejectedValue(Object.assign(new ApiError('x', 409, 'unknown', 'CONNECTION_NOT_APPROVED'))));
    const dialog = await openUse('Web Navigator');
    await userEvent.selectOptions(await within(dialog).findByLabelText('Connection'), 'b1');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await within(dialog).findByText(/not approved yet/)).toBeInTheDocument();
  });
});

describe('preview', () => {
  it('shows the connections needed and the example input as formatted JSON', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Preview Data Fetcher' }));
    expect(await screen.findByText('Needs connections: Relational, 1 to 2')).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Example input' })).toHaveTextContent('PO-100001');
  });
});

describe('helpers', () => {
  it('words the connection need', () => {
    expect(connectionNeedText(NAVIGATOR.connectionTools!)).toBe('Needs connections: Browser, exactly 1');
    expect(connectionNeedText({ ...FETCHER.connectionTools!, maxConnections: 5 })).toBe('Needs connections: Relational, 1 to 5');
  });

  it('matches engines and bounds', () => {
    expect(connectionMatchesEngine('Relational', 'sql-server')).toBe(true);
    expect(connectionMatchesEngine('Relational', 'browser')).toBe(false);
    expect(connectionMatchesEngine('Browser', 'browser')).toBe(true);
    expect(usableConnections(CONNECTIONS as never, 'Relational')).toHaveLength(3);
    expect(validateConnectionChoice(FETCHER.connectionTools!, ['a', 'b', 'c'])).toEqual(['Choose at most 2 Relational connections.']);
    expect(validateConnectionChoice(FETCHER.connectionTools!, ['a'])).toEqual([]);
  });

  it('maps every new error code to a plain sentence that says nothing was created', () => {
    const codes = ['CONNECTIONS_REQUIRED', 'TOO_MANY_CONNECTIONS', 'DUPLICATE_CONNECTION', 'CONNECTIONS_NOT_ACCEPTED', 'CONNECTION_ENGINE_MISMATCH', 'CREDENTIAL_ASSET_NOT_SUPPORTED', 'CREDENTIAL_ASSET_INVALID', 'SECURE_TEXT_ASSET_NOT_FOUND', 'SECURE_TEXT_SCOPE_MISMATCH', 'TEMPLATE_TOOL_LIMIT', 'CONNECTION_NOT_APPROVED', 'CONNECTION_ARCHIVED', 'OPERATION_NOT_AVAILABLE'];
    for (const code of codes) {
      const text = describeUseFailure(new ApiError('raw server text', code.startsWith('CONNECTION_') && code !== 'CONNECTION_ENGINE_MISMATCH' ? 409 : 400, 'unknown', code));
      expect(text, code).toMatch(/Nothing was created\.$/);
      expect(text, code).not.toContain(code);
      expect(text, code).not.toContain('raw server text');
    }
    expect(describeUseFailure(new ApiError('Connection not found.', 404, 'not-found'))).toMatch(/chosen connections was not found/);
  });
});
