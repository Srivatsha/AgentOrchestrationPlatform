/**
 * File: BrowserTool.editor.test.tsx
 * Added 2026-11-19 (build-browser-engine). Component tests for the tool editor's browser path: a Browser connection switches the
 * operation list to the BrowserAutomation catalog (Planned ones disabled), the closed schema is previewed, type_into offers
 * secure text from a Credential asset (shared or of the tool's project; no text box for a secret), the typing origin is stated, the
 * save sends the secure reference as `{ credentialAsset, field }`, and a stored secure tool is read back and shown read-only. Also the
 * Browser engine choice in the new-definition dialog and the array connection parameter (deprecated outboundHosts shown as no effect, SE-D03).
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { AssetSummary, IAssetClient } from '@/shared/api/IAssetClient';
import type { ConnectorOperation } from '@/shared/api/IConnectorOperationsClient';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, DEFINITION_DETAIL, DEFINITION, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision } from '@/shared/test/connectorFrameworkFixtures';
import { TOOL_ID, TOOL_SUMMARY, fakeConnectorClient, fakeOperationsClient, fakeToolClient, toolVersion } from '@/shared/test/agentHubFixtures';
import { ToolEditor } from '../ToolEditor';
import { CreateDefinitionDialog } from './CreateDefinitionDialog';
import { DEPRECATED_PARAMETERS, fieldsFor, formFromRevision, toRevisionInput } from './connectionForm';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.toolsManage];

/** A browser operation as the catalog reports it once the engine is registered. */
function op(operationKey: string, displayName: string, status: 'Available' | 'Planned', inputSchema: object): ConnectorOperation {
  return {
    connectorType: 'BrowserAutomation',
    operationKey,
    displayName,
    category: 'Element interaction',
    description: `${displayName} on the page.`,
    inputSchemaJson: JSON.stringify(inputSchema),
    outputSchemaJson: '{"type":"object","properties":{}}',
    sideEffect: 'Write',
    credentialScopeHint: null,
    risk: 'Normal',
    status,
    minConnectorVersion: '1.0.0',
  };
}

const TYPE_INTO = op('type_into', 'Type into', 'Available', {
  type: 'object',
  required: ['target'],
  properties: { target: { type: 'string' }, text: { type: 'string' }, secureTextRef: { type: 'object' }, timeoutMs: { type: 'integer' } },
});
const CLICK = op('click', 'Click', 'Available', { type: 'object', properties: { target: { type: 'string' } } });
const INJECT = op('inject_javascript', 'Inject JavaScript', 'Planned', { type: 'object', properties: { script: { type: 'string' } } });

/** One asset row for the picker. */
function asset(name: string, assetTypeName: AssetSummary['assetTypeName'], projectId: string | null): AssetSummary {
  return { name, projectId, assetTypeName, valuePreview: null, credentialTargetType: assetTypeName === 'Credential' ? 'Browser' : null, credentialScopeName: assetTypeName === 'Credential' ? 'vault-scope' : null, updatedAt: '2026-11-20T09:00:00Z' };
}

/** The tool in these tests belongs to PROJECT: assets of another project, and non-Credential assets, are never offered. */
const PROJECT = '11111111-0000-0000-0000-000000000042';
const ASSETS: AssetSummary[] = [asset('portal-login', 'Credential', null), asset('team-login', 'Credential', PROJECT), asset('other-login', 'Credential', 'zzzzzzzz-0000-0000-0000-000000000009'), asset('greeting', 'Text', null)];

/** Mounts the tool editor with a Browser definition and a connection whose active revision has a scope and a start URL. */
function mount(opts: { scope?: string | null; toolClient?: ReturnType<typeof fakeToolClient>; codes?: readonly string[]; assets?: AssetSummary[] } = {}) {
  const toolClient = opts.toolClient ?? fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: { ...TOOL_SUMMARY, projectId: PROJECT }, versions: [toolVersion()] }) });
  const scope = opts.scope === undefined ? 'portal-login' : opts.scope;
  const browserRevision = revision({ baseUrl: 'https://portal.example.com/login', credentialTargetType: scope ? 'Browser' : null, credentialScopeName: scope, parametersJson: '{}' });
  renderFramework(<ToolEditor toolId={TOOL_ID} onBack={vi.fn()} />, {
    codes: opts.codes ?? AUTHOR,
    clients: {
      assetClient: { listAssets: vi.fn().mockResolvedValue(opts.assets ?? ASSETS) } as unknown as IAssetClient,
      toolCatalogClient: toolClient,
      connectorCatalogClient: fakeConnectorClient(),
      connectorOperationsClient: fakeOperationsClient({ listOperations: vi.fn().mockResolvedValue([CLICK, TYPE_INTO, INJECT]) }),
      connectionsClient: fakeConnectionsClient({
        listConnections: vi.fn().mockResolvedValue([{ ...CONNECTION, name: 'Portal', definitionKey: 'portal' }]),
        getConnection: vi.fn().mockResolvedValue({ ...CONNECTION_DETAIL, revisions: [browserRevision] }),
      }),
      connectorDefinitionsClient: fakeDefinitionsClient({ getDefinition: vi.fn().mockResolvedValue({ ...DEFINITION_DETAIL, definition: { ...DEFINITION, engine: 'Browser', provider: 'playwright' } }) }),
    },
  });
  return toolClient;
}

/** Picks the connection from a definition and the connection, then waits for the browser operations. */
async function chooseConnection() {
  fireEvent.click(await screen.findByLabelText('Connection from a definition'));
  fireEvent.change(await screen.findByLabelText('Connection'), { target: { value: CONN_ID } });
  await waitFor(() => expect(screen.getByRole('option', { name: 'Click (click)' })).toBeInTheDocument());
}

describe('ToolEditor: browser tool', () => {
  it('lists the browser operations from the catalog and disables Planned ones', async () => {
    mount();
    await chooseConnection();
    expect(screen.getByRole('option', { name: 'Inject JavaScript (inject_javascript) - Planned: cannot run yet' })).toBeDisabled();
    expect(screen.getByRole('option', { name: 'Type into (type_into)' })).toBeEnabled();
  });

  it('shows the closed schema the model gets and drops a property once it is fixed', async () => {
    mount();
    await chooseConnection();
    fireEvent.change(screen.getByLabelText('Operation'), { target: { value: 'type_into' } });
    const preview = await screen.findByLabelText('Closed schema offered to the model');
    expect(preview.textContent).toContain('"target"');
    expect(preview.textContent).toContain('"additionalProperties": false');
    expect(preview.textContent).not.toContain('secureTextRef');
    fireEvent.change(screen.getByLabelText('Parameter to fix'), { target: { value: 'timeoutMs' } });
    fireEvent.click(screen.getByRole('button', { name: 'Fix this parameter' }));
    await waitFor(() => expect(screen.getByLabelText('Closed schema offered to the model').textContent).not.toContain('timeoutMs'));
  });

  it('offers secure text only for type_into, with a Credential asset picker (shared and the tool project only), the typing site stated, and no secret box', async () => {
    mount();
    await chooseConnection();
    fireEvent.change(screen.getByLabelText('Operation'), { target: { value: 'click' } });
    expect(screen.queryByTestId('secure-text')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Operation'), { target: { value: 'type_into' } });
    fireEvent.click(await screen.findByLabelText(/Type a secure value/));
    const picker = (await screen.findByLabelText('Credential asset')) as HTMLSelectElement;
    await waitFor(() => expect(picker.options.length).toBeGreaterThan(1));
    expect(Array.from(picker.options).map((o) => o.textContent)).toEqual(['Choose a Credential asset', 'portal-login (shared)', 'team-login']);
    expect(screen.getByLabelText('Credential field')).toBeInTheDocument();
    expect((await screen.findByTestId('secure-host-note')).textContent).toContain('portal.example.com');
    expect(screen.queryByLabelText(/password value|secret value/i)).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Credential scope')).not.toBeInTheDocument();
    // The model no longer sees text.
    expect(screen.getByLabelText('Closed schema offered to the model').textContent).not.toContain('"text"');
  });

  it('refuses secure text until a Credential asset is chosen, and hints when there is none', async () => {
    mount({ assets: [asset('greeting', 'Text', null)] });
    await chooseConnection();
    fireEvent.change(screen.getByLabelText('Operation'), { target: { value: 'type_into' } });
    fireEvent.click(await screen.findByLabelText(/Type a secure value/));
    expect(await screen.findByText(/There is no Credential asset in this tool's project or shared/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/Choose the Credential asset whose login is typed/)).toBeInTheDocument();
  });

  it('saves a browser tool with the secure reference as a Credential asset name and field, never a value', async () => {
    const toolClient = mount();
    await chooseConnection();
    fireEvent.change(screen.getByLabelText('Operation'), { target: { value: 'type_into' } });
    fireEvent.click(await screen.findByLabelText(/Type a secure value/));
    const picker = (await screen.findByLabelText('Credential asset')) as HTMLSelectElement;
    await waitFor(() => expect(picker.options.length).toBeGreaterThan(1));
    fireEvent.change(picker, { target: { value: 'portal-login' } });
    fireEvent.change(screen.getByLabelText('Credential field'), { target: { value: 'username' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalled());
    const draft = toolClient.saveToolDraft.mock.calls[0][1];
    expect(draft).toMatchObject({
      connectorType: 'BrowserAutomation',
      definitionOperationKey: 'type_into',
      connectionId: CONN_ID,
      credentialTargetType: 'Browser',
      credentialScopeName: 'portal-login',
      fixedParameters: { secureTextRef: { credentialAsset: 'portal-login', field: 'username' } },
    });
    expect(JSON.stringify(draft)).not.toMatch(/"text"/);
    expect(JSON.stringify(draft)).not.toMatch(/credentialScope"?:"?portal-login"?,"field/);
  });

  it('reads a stored secure browser tool back and states it read-only in the history', async () => {
    const stored = toolVersion({
      connectorType: 'BrowserAutomation',
      isDefinitionBacked: true,
      connectionId: CONN_ID,
      connectorDefinitionVersionId: 'bbbbbbbb-0000-0000-0000-000000000001',
      definitionOperationKey: 'type_into',
      credentialTargetType: 'Browser',
      credentialScopeName: 'portal-login',
      fixedParametersJson: '{"secureTextRef":{"credentialAsset":"portal-login","field":"password"}}',
    });
    mount({ toolClient: fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [stored] }) }) });
    expect((await screen.findByTestId('secure-text-readonly')).textContent).toMatch(/password from Credential asset portal-login/);
    await waitFor(() => expect((screen.getByLabelText(/Type a secure value/) as HTMLInputElement).checked).toBe(true));
    // The secure reference is not shown as a plain fixed parameter.
    expect(screen.queryByTestId('fixed-parameters-readonly')).not.toBeInTheDocument();
  });
});

describe('CreateDefinitionDialog: Browser engine', () => {
  it('sends the Browser engine, the playwright provider and a manifest with no operations', async () => {
    const definitionsClient = fakeDefinitionsClient();
    renderFramework(<CreateDefinitionDialog onCreated={vi.fn()} onClose={vi.fn()} />, { clients: { connectorDefinitionsClient: definitionsClient } });
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'portal' } });
    fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Portal' } });
    fireEvent.change(screen.getByLabelText('Engine'), { target: { value: 'Browser' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(definitionsClient.createDefinition).toHaveBeenCalled());
    const input = definitionsClient.createDefinition.mock.calls[0][0];
    expect(input).toMatchObject({ engine: 'Browser', provider: 'playwright', key: 'portal' });
    expect((input.manifest as { operations: unknown[] }).operations).toEqual([]);
  });

  it('keeps HTTP API as the default engine and sends no manifest', async () => {
    const definitionsClient = fakeDefinitionsClient();
    renderFramework(<CreateDefinitionDialog onCreated={vi.fn()} onClose={vi.fn()} />, { clients: { connectorDefinitionsClient: definitionsClient } });
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'orders' } });
    fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Orders' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(definitionsClient.createDefinition).toHaveBeenCalled());
    expect(definitionsClient.createDefinition.mock.calls[0][0]).toMatchObject({ engine: 'HttpApi', provider: 'generic' });
    expect(definitionsClient.createDefinition.mock.calls[0][0]).not.toHaveProperty('manifest');
  });
});

describe('connectionForm: array parameter', () => {
  it('sends a list of hosts typed as text and reads it back as text', () => {
    const fields = [{ name: 'outboundHosts', type: 'array', required: false, description: '' }];
    const values = { baseUrl: 'https://portal.example.com', params: { outboundHosts: 'cdn.example.com, .static.example.com\napi.example.com' }, credentialTargetType: '', credentialScopeName: '', maxRecords: '10' };
    expect(toRevisionInput(values, fields).parameters).toEqual({ outboundHosts: ['cdn.example.com', '.static.example.com', 'api.example.com'] });
    const back = formFromRevision(revision({ parametersJson: '{"outboundHosts":["a.example.com","b.example.com"]}' }));
    expect(back.params.outboundHosts).toBe('a.example.com, b.example.com');
  });

  it('SE-D03: marks outboundHosts as deprecated with no effect, whatever the stored description says, and keeps its value', () => {
    const values = { baseUrl: 'https://portal.example.com', params: { outboundHosts: 'cdn.example.com' }, credentialTargetType: '', credentialScopeName: '', maxRecords: '10' };
    const [field] = fieldsFor([{ name: 'outboundHosts', type: 'array', required: true, description: 'Hosts the browser may reach besides the start host.' }], values);
    expect(field.deprecated).toBe(true);
    expect(field.required).toBe(false);
    expect(field.description).toBe(DEPRECATED_PARAMETERS.outboundHosts);
    expect(field.description).toMatch(/No effect/);
    expect(toRevisionInput(values, [field]).parameters).toEqual({ outboundHosts: ['cdn.example.com'] });
  });
});
