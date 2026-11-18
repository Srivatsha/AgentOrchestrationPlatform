/**
 * File: ToolAndArtifacts.test.tsx
 * Added 2026-11-18 (build-connector-framework). Component tests for (1) the tool editor's definition-backed path, which
 * must send exactly the pin fields and the connection's credential names, and words a refusal code in plain language,
 * (2) the artifact Download control and the tenant retention setting, and (3) one plain message per test result code.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../api/errors';
import { PERMISSIONS } from '../../../auth/permissions';
import {
  ARTIFACT_ID, CONNECTION_DETAIL, CONN_ID, DEF_V1, REV_1, connectionTest, fakeArtifactClient, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision,
} from '../../../test/connectorFrameworkFixtures';
import { TOOL_ID, TOOL_SUMMARY, fakeConnectorClient, fakeToolClient, toolVersion } from '../../../test/agentHubFixtures';
import { ToolEditor } from '../ToolEditor';
import { ArtifactDownloadButton, ArtifactLinks, ArtifactRetentionSetting, findArtifactIds } from './ArtifactParts';
import { describeTestOutcome } from './connectionTestMessages';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.toolsManage];

/** Mounts the tool editor with the framework fakes. */
function mountTool(toolClient = fakeToolClient(), codes: readonly string[] = AUTHOR) {
  renderFramework(<ToolEditor toolId={TOOL_ID} onBack={vi.fn()} />, {
    codes,
    clients: {
      toolCatalogClient: toolClient,
      connectorCatalogClient: fakeConnectorClient(),
      connectionsClient: fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ ...CONNECTION_DETAIL, revisions: [revision()] }) }),
      connectorDefinitionsClient: fakeDefinitionsClient(),
    },
  });
  return toolClient;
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
