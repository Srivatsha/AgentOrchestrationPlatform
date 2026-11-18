/**
 * File: ToolAndArtifacts.test.tsx
 * Added 2026-11-18 (build-connector-framework). Component tests for (1) the tool editor's definition-backed path, which
 * must send exactly the pin fields and the connection's credential names, and words a refusal code in plain language,
 * (2) the artifact Download control and the tenant retention setting, and (3) one plain message per test result code.
 * Updated 2026-11-18 (revision 1): fixed parameters (picked, typed by declared type and enum, sent as `fixedParameters`, labelled
 * fixed, refusals worded plainly, a published version shows them read-only).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import {
  ARTIFACT_ID, CONNECTION_DETAIL, CONN_ID, DEF_V1, MANIFEST_V1, REV_1, connectionTest, fakeArtifactClient, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision, versionRecord,
} from '@/shared/test/connectorFrameworkFixtures';
import { TOOL_ID, TOOL_SUMMARY, fakeConnectorClient, fakeToolClient, toolVersion } from '@/shared/test/agentHubFixtures';
import { ToolEditor } from '../ToolEditor';
import { ArtifactDownloadButton, ArtifactLinks, ArtifactRetentionSetting, findArtifactIds } from './ArtifactParts';
import { describeTestOutcome } from './connectionTestMessages';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.toolsManage];

/** Mounts the tool editor with the framework fakes. */
function mountTool(toolClient = fakeToolClient(), codes: readonly string[] = AUTHOR, definitionsClient = fakeDefinitionsClient()) {
  renderFramework(<ToolEditor toolId={TOOL_ID} onBack={vi.fn()} />, {
    codes,
    clients: {
      toolCatalogClient: toolClient,
      connectorCatalogClient: fakeConnectorClient(),
      connectionsClient: fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ ...CONNECTION_DETAIL, revisions: [revision()] }) }),
      connectorDefinitionsClient: definitionsClient,
    },
  });
  return toolClient;
}

/** A definitions client whose pinned version declares parameters on list_orders: an enum string, an integer, a boolean and a free string. */
function definitionsWithParameters() {
  const parameters = [
    { name: 'status', in: 'query', type: 'string', enum: ['open', 'closed'] },
    { name: 'page_size', in: 'query', type: 'integer' },
    { name: 'include_totals', in: 'query', type: 'boolean' },
    { name: 'region', in: 'query', type: 'string' },
  ];
  const manifest = { ...MANIFEST_V1, operations: [{ ...MANIFEST_V1.operations[0], parameters }] };
  return fakeDefinitionsClient({ getVersion: vi.fn().mockResolvedValue(versionRecord({ manifestJson: JSON.stringify(manifest) })) });
}

/** Chooses the connection and the list_orders operation. */
async function chooseOrdersOperation() {
  fireEvent.click(await screen.findByLabelText('Connection from a definition'));
  fireEvent.change(await screen.findByLabelText('Connection'), { target: { value: CONN_ID } });
  await screen.findByLabelText('Operation');
  await waitFor(() => expect(screen.getByRole('option', { name: 'List orders (list_orders)' })).toBeInTheDocument());
  fireEvent.change(screen.getByLabelText('Operation'), { target: { value: 'list_orders' } });
}

/** Fixes one declared parameter through the picker. */
async function fixParameter(name: string) {
  const pick = await screen.findByLabelText('Parameter to fix');
  await waitFor(() => expect(within(pick).getByRole('option', { name: new RegExp(`^${name} `) })).toBeInTheDocument());
  fireEvent.change(pick, { target: { value: name } });
  fireEvent.click(screen.getByRole('button', { name: 'Fix this parameter' }));
}

describe('ToolEditor: connection from a definition', () => {
  it('picks a connection then an operation and sends exactly the pin fields with credential names', async () => {
    const toolClient = mountTool();
    fireEvent.click(await screen.findByLabelText('Connection from a definition'));
    fireEvent.change(await screen.findByLabelText('Connection'), { target: { value: CONN_ID } });
    const operation = await screen.findByLabelText('Operation');
    await waitFor(() => expect(screen.getByRole('option', { name: 'List orders (list_orders)' })).toBeInTheDocument());
    fireEvent.change(operation, { target: { value: 'list_orders' } });
    fireEvent.change(screen.getByLabelText(/Max records per call/), { target: { value: '100' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalled());
    const [id, draft] = toolClient.saveToolDraft.mock.calls[0];
    expect(id).toBe(TOOL_ID);
    expect(draft).toMatchObject({
      connectorType: 'HttpApi',
      operationConfigJson: '{}',
      sideEffect: 'ReadOnly',
      connectorDefinitionVersionId: DEF_V1,
      connectionId: CONN_ID,
      definitionOperationKey: 'list_orders',
      maxRecordsPerCall: 100,
      credentialTargetType: 'HttpApi',
      credentialScopeName: 'orders-read',
    });
    expect(draft).not.toHaveProperty('connectorOperationKey');
  });

  it('refuses a save without an operation and a cap above 1,000, sending nothing', async () => {
    const toolClient = mountTool();
    fireEvent.click(await screen.findByLabelText('Connection from a definition'));
    fireEvent.change(await screen.findByLabelText('Connection'), { target: { value: CONN_ID } });
    await screen.findByLabelText('Operation');
    fireEvent.change(screen.getByLabelText(/Max records per call/), { target: { value: '5000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect((await screen.findAllByText(/Choose an operation./)).length).toBeGreaterThan(0);
    expect(toolClient.saveToolDraft).not.toHaveBeenCalled();
  });

  it('says in plain words why a definition-backed version cannot run', async () => {
    const v = toolVersion({ isDefinitionBacked: true, definitionRefusalCode: 'CONNECTION_NOT_ACTIVE', connectionId: CONN_ID, connectorDefinitionVersionId: DEF_V1, definitionOperationKey: 'list_orders' });
    mountTool(fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [v] }) }));
    expect(await screen.findByText(/has no Active revision/)).toBeInTheDocument();
    expect(screen.queryByText('CONNECTION_NOT_ACTIVE')).not.toBeInTheDocument();
  });

  it('fixes declared parameters, typed by their declared type, and sends them as fixedParameters', async () => {
    const toolClient = mountTool(fakeToolClient(), AUTHOR, definitionsWithParameters());
    await chooseOrdersOperation();
    await fixParameter('status');
    fireEvent.change(screen.getByLabelText('status'), { target: { value: 'open' } });
    await fixParameter('page_size');
    fireEvent.change(screen.getByLabelText('page_size'), { target: { value: '25' } });
    await fixParameter('include_totals');
    fireEvent.change(screen.getByLabelText('include_totals'), { target: { value: 'false' } });
    expect(screen.getAllByText('fixed')).toHaveLength(3);
    expect(within(screen.getByLabelText('Parameter to fix')).queryByRole('option', { name: /^status / })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalled());
    expect(toolClient.saveToolDraft.mock.calls[0][1].fixedParameters).toEqual({ status: 'open', page_size: 25, include_totals: false });
  });

  it('offers an enum parameter as a choice of its allowed values only', async () => {
    mountTool(fakeToolClient(), AUTHOR, definitionsWithParameters());
    await chooseOrdersOperation();
    await fixParameter('status');
    const choice = screen.getByLabelText('status');
    expect(choice.tagName).toBe('SELECT');
    expect(within(choice).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose a value', 'open', 'closed']);
  });

  it('refuses a fixed parameter with no value or a non-integer value, sending nothing', async () => {
    const toolClient = mountTool(fakeToolClient(), AUTHOR, definitionsWithParameters());
    await chooseOrdersOperation();
    await fixParameter('page_size');
    fireEvent.change(screen.getByLabelText('page_size'), { target: { value: '2.5' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/must be a whole number/)).toBeInTheDocument();
    expect(toolClient.saveToolDraft).not.toHaveBeenCalled();
  });

  it('omits fixedParameters when none is fixed, and a removed one is not sent', async () => {
    const toolClient = mountTool(fakeToolClient(), AUTHOR, definitionsWithParameters());
    await chooseOrdersOperation();
    await fixParameter('region');
    fireEvent.click(screen.getByRole('button', { name: 'Remove fixed parameter region' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalled());
    expect(toolClient.saveToolDraft.mock.calls[0][1]).not.toHaveProperty('fixedParameters');
  });

  it('words FIXED_PARAMETERS_INVALID and the secret refusal in plain language', async () => {
    const invalid = new ApiError('The request is invalid.', 400, 'validation', 'FIXED_PARAMETERS_INVALID');
    invalid.detail = "fixedParameters value for 'status': An argument is not one of the allowed values.";
    const toolClient = mountTool(fakeToolClient({ saveToolDraft: vi.fn().mockRejectedValueOnce(invalid) }), AUTHOR, definitionsWithParameters());
    await chooseOrdersOperation();
    await fixParameter('region');
    fireEvent.change(screen.getByLabelText('region'), { target: { value: 'eu' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/A fixed parameter was not accepted, so nothing was saved/)).toBeInTheDocument();
    expect(screen.getByText(/not one of the allowed values/)).toBeInTheDocument();
    expect(screen.queryByText('FIXED_PARAMETERS_INVALID')).not.toBeInTheDocument();
    const secret = new ApiError('The request is invalid.', 400, 'validation');
    secret.detail = 'fixedParameters must not contain secrets; it looks like it does at: $.region. Reference a credential scope on the tool instead.';
    toolClient.saveToolDraft.mockRejectedValueOnce(secret);
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/looks like a secret, so nothing was saved/)).toBeInTheDocument();
  });

  it('shows the fixed parameters of a published version read-only', async () => {
    const v = toolVersion({ status: 'Published', isDefinitionBacked: true, connectionId: CONN_ID, connectorDefinitionVersionId: DEF_V1, definitionOperationKey: 'list_orders', fixedParametersJson: '{"status":"open","page_size":25}' });
    mountTool(fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [v] }) }), [PERMISSIONS.agentsView], definitionsWithParameters());
    const note = await screen.findByTestId('fixed-parameters-readonly');
    expect(note).toHaveTextContent('status = open');
    expect(note).toHaveTextContent('page_size = 25');
    expect(note).toHaveTextContent('not offered to the model');
    expect(screen.queryByRole('button', { name: 'Fix this parameter' })).not.toBeInTheDocument();
  });

  it('keeps the built-in connector path as it was', async () => {
    const toolClient = mountTool();
    expect(await screen.findByLabelText('Built-in connector')).toBeChecked();
    fireEvent.change(screen.getByLabelText('Input schema (JSON)'), { target: { value: '{"type":"object"}' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalled());
    expect(toolClient.saveToolDraft.mock.calls[0][1]).not.toHaveProperty('connectionId');
  });
});

describe('Artifacts', () => {
  it('finds artifact ids in a step output', () => {
    expect(findArtifactIds(`{"truncated":true,"artifactId":"${ARTIFACT_ID}"}`)).toEqual([ARTIFACT_ID]);
    expect(findArtifactIds('{"rows":[]}')).toEqual([]);
    expect(findArtifactIds(null)).toEqual([]);
  });

  it('shows nothing for an output without an artifact', () => {
    renderFramework(<ArtifactLinks text='{"rows":[]}' />, { codes: [PERMISSIONS.artifactsDownload] });
    expect(screen.queryByTestId('artifact-links')).not.toBeInTheDocument();
  });

  it('offers Download to a holder of artifacts.download and calls the client', async () => {
    const artifactClient = fakeArtifactClient();
    const saved = vi.fn();
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    HTMLAnchorElement.prototype.click = saved;
    renderFramework(<ArtifactLinks text={`{"artifactId":"${ARTIFACT_ID}"}`} />, { codes: [PERMISSIONS.artifactsDownload], clients: { artifactClient } });
    fireEvent.click(screen.getByRole('button', { name: `Download artifact ${ARTIFACT_ID}` }));
    await waitFor(() => expect(artifactClient.download).toHaveBeenCalledWith(ARTIFACT_ID));
  });

  it('shows a note instead of the button without the permission', () => {
    renderFramework(<ArtifactDownloadButton artifactId={ARTIFACT_ID} />, { codes: [PERMISSIONS.agentsView] });
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.getByText(/needs permission to download artifacts/)).toBeInTheDocument();
  });

  it('words a 404 without saying whether it expired', async () => {
    const artifactClient = fakeArtifactClient({ download: vi.fn().mockRejectedValue(new ApiError('x', 404, 'not-found')) });
    renderFramework(<ArtifactDownloadButton artifactId={ARTIFACT_ID} />, { codes: [PERMISSIONS.artifactsDownload], clients: { artifactClient } });
    fireEvent.click(screen.getByRole('button'));
    expect(await screen.findByRole('alert')).toHaveTextContent(/not available/);
  });

  it('hides the retention setting from anyone but tenant administrators', () => {
    renderFramework(<ArtifactRetentionSetting />, { codes: [PERMISSIONS.agentsView] });
    expect(screen.queryByLabelText(/Keep artifacts for/)).not.toBeInTheDocument();
  });

  it('lets an administrator save a retention from 1 to 365 days and refuses others', async () => {
    const artifactClient = fakeArtifactClient();
    renderFramework(<ArtifactRetentionSetting />, { codes: [PERMISSIONS.personasManage], clients: { artifactClient } });
    const field = await screen.findByLabelText(/Keep artifacts for/);
    expect(field).toHaveValue('30');
    fireEvent.change(field, { target: { value: '400' } });
    expect(screen.getByRole('button', { name: 'Save retention' })).toBeDisabled();
    fireEvent.change(field, { target: { value: '60' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save retention' }));
    await waitFor(() => expect(artifactClient.setRetentionDays).toHaveBeenCalledWith(60));
    expect(await screen.findByText('Retention is now 60 days.')).toBeInTheDocument();
  });
});

describe('describeTestOutcome', () => {
  it('has a distinct plain sentence for every result code and for Expired', () => {
    const codes = ['OK', 'HOST_NOT_ALLOWED', 'PRIVATE_ADDRESS', 'DNS_FAILED', 'CONNECT_FAILED', 'TLS_FAILED', 'TIMEOUT', 'HTTP_STATUS', 'REDIRECT_NOT_FOLLOWED'] as const;
    const seen = new Set<string>();
    for (const resultCode of codes) {
      const o = describeTestOutcome(connectionTest({ status: 'Completed', resultCode, revisionId: REV_1 }));
      expect(o.tone).toBe(resultCode === 'OK' ? 'success' : 'failure');
      expect(o.message).not.toContain(resultCode);
      seen.add(o.message);
    }
    expect(seen.size).toBe(codes.length);
    expect(describeTestOutcome(connectionTest({ status: 'Expired' })).tone).toBe('expired');
  });
});
