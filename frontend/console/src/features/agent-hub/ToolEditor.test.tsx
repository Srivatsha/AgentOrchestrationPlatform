/**
 * File: ToolEditor.test.tsx
 * Added 2026-11-13 (build-library-console). Component tests for the tool editor with the client interfaces faked:
 * the connector choice from the connector catalog, JSON validation in the browser, the credential pointer (names
 * only), permission gating of save, publish and archive, the maker-checker note and refusal, the 409 reload flow,
 * the diff between versions, and the read-only archived state with Unarchive.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { TOOL_ID, TOOL_SUMMARY, TOOL_V2, fakeConnectorClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { fakeApprovalSettingsClient } from '@/shared/test/fakeApprovalSettingsClient';
import { ToolEditor, isJsonObject } from './ToolEditor';

const VIEW = PERMISSIONS.agentsView;
const AUTHOR = [VIEW, PERMISSIONS.toolsManage];
const PUBLISHER = [VIEW, PERMISSIONS.toolsManage, PERMISSIONS.toolsPublish];

/** A tool with a published v1 and a draft v2 that writes and names a credential scope. */
function withDraft() {
  const draft = toolVersion({
    toolVersionId: TOOL_V2,
    versionNumber: 2,
    status: 'Draft',
    publishedAt: null,
    publishedBy: null,
    rowVersion: '00000000000000B2',
    sideEffect: 'Write',
    credentialTargetType: 'Salesforce',
    credentialScopeName: 'orders-write',
    inputSchemaJson: '{"type":"object","properties":{"id":{"type":"string"}}}',
  });
  return fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: { ...TOOL_SUMMARY, draftVersionId: TOOL_V2, latestVersionNumber: 2 }, versions: [toolVersion(), draft] }) });
}

/** Mounts the editor on the sample tool. */
function mount(codes: readonly string[], toolClient = fakeToolClient()) {
  const onBack = vi.fn();
  renderHub(<ToolEditor toolId={TOOL_ID} onBack={onBack} />, { codes, clients: { toolCatalogClient: toolClient, connectorCatalogClient: fakeConnectorClient() } });
  return { onBack, toolClient };
}

describe('isJsonObject', () => {
  it('accepts objects only', () => {
    expect(isJsonObject('{}')).toBe(true);
    expect(isJsonObject('{"a":1}')).toBe(true);
    expect(isJsonObject('[]')).toBe(false);
    expect(isJsonObject('"x"')).toBe(false);
    expect(isJsonObject('null')).toBe(false);
    expect(isJsonObject('{bad')).toBe(false);
  });
});

describe('ToolEditor: reading and gating', () => {
  it('shows project and status but no owner, the connector from the catalog, and the version history', async () => {
    mount([VIEW]);
    expect(await screen.findByRole('heading', { name: 'lookup_order' })).toBeInTheDocument();
    expect(screen.getByText('Support')).toBeInTheDocument();
    expect(screen.queryByText('Owner')).not.toBeInTheDocument();
    expect(await screen.findByRole('option', { name: 'Generic HTTP/REST API (HttpApi)' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Versions of this tool' })).toBeInTheDocument();
  });

  it('is read-only without tools.manage', async () => {
    mount([VIEW]);
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(screen.getByLabelText('Input schema (JSON)')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.getByText(/needs permission to manage tools/)).toBeInTheDocument();
  });

  it('hides Publish without tools.publish and Archive without tools.archive', async () => {
    mount(AUTHOR);
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Publish/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /archive/i })).not.toBeInTheDocument();
  });

  it('shows Archive and a danger confirmation to a holder of tools.archive', async () => {
    const { toolClient } = mount([...AUTHOR, PERMISSIONS.toolsArchive]);
    fireEvent.click(await screen.findByRole('button', { name: 'Archive lookup_order' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(toolClient.archiveTool).toHaveBeenCalledWith(TOOL_ID));
  });

  it('an archived tool is read-only and offers Unarchive to a holder of tools.archive', async () => {
    const client = fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: { ...TOOL_SUMMARY, isArchived: true, archivedAt: '2026-11-10T00:00:00Z' }, versions: [toolVersion()] }) });
    mount([...PUBLISHER, PERMISSIONS.toolsArchive], client);
    expect(await screen.findByText(/This tool is archived/)).toBeInTheDocument();
    expect(screen.getByLabelText('Input schema (JSON)')).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Unarchive lookup_order' }));
    await waitFor(() => expect(client.unarchiveTool).toHaveBeenCalledWith(TOOL_ID));
  });
});

describe('ToolEditor: save and validate', () => {
  it('refuses a schema that is not JSON, in the browser, and sends nothing', async () => {
    const { toolClient } = mount(AUTHOR);
    const schema = await screen.findByLabelText('Input schema (JSON)');
    fireEvent.change(schema, { target: { value: '{"type": ' } });
    expect(screen.getAllByText('This is not valid JSON for an object.').length).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/Input schema must be valid JSON/)).toBeInTheDocument();
    expect(toolClient.saveToolDraft).not.toHaveBeenCalled();
  });

  it('requires the credential target type and scope name together', async () => {
    const { toolClient } = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Credential scope name'), { target: { value: 'orders' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/must both be filled in, or both left empty/)).toBeInTheDocument();
    expect(toolClient.saveToolDraft).not.toHaveBeenCalled();
  });

  it('saves the draft with the connector, schema, side effect and credential NAMES', async () => {
    const { toolClient } = mount(AUTHOR);
    await screen.findByTestId('operation-summary');
    expect(screen.queryByLabelText('Side effect')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Credential target type'), { target: { value: 'Salesforce' } });
    fireEvent.change(screen.getByLabelText('Credential scope name'), { target: { value: 'orders-write' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalledTimes(1));
    expect(toolClient.saveToolDraft).toHaveBeenCalledWith(TOOL_ID, {
      connectorType: 'HttpApi',
      operationConfigJson: '{}',
      inputSchemaJson: '{"type":"object","properties":{}}',
      sideEffect: 'Write',
      credentialTargetType: 'Salesforce',
      credentialScopeName: 'orders-write',
    });
  });

  it('shows the server reason when a save is refused (400 detail)', async () => {
    const err = new ApiError('The request is invalid.', 400, 'validation');
    err.detail = 'OperationConfigJson must not contain secrets; it looks like it does at: $.pas***';
    const { toolClient } = mount(AUTHOR, fakeToolClient({ saveToolDraft: vi.fn().mockRejectedValue(err) }));
    fireEvent.change(await screen.findByLabelText('Operation settings (JSON)'), { target: { value: '{"a":1}' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/must not contain secrets/)).toBeInTheDocument();
    expect(toolClient.saveToolDraft).toHaveBeenCalled();
  });
});

describe('ToolEditor: publish', () => {
  it('shows the maker-checker note for a tool that writes or names a credential scope', async () => {
    mount(PUBLISHER, withDraft());
    expect(await screen.findByText(/a different person must publish it/)).toBeInTheDocument();
  });

  it('says a second person is not required when the tenant rule is off, and shows "Approved by you" on a self-published version', async () => {
    const toolClient = fakeToolClient({
      getTool: vi.fn().mockResolvedValue({
        tool: { ...TOOL_SUMMARY, draftVersionId: TOOL_V2, latestVersionNumber: 2 },
        versions: [toolVersion({ authoredBy: 'u1', publishedBy: 'u1' }), toolVersion({ toolVersionId: TOOL_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, sideEffect: 'Write', credentialTargetType: 'Salesforce', credentialScopeName: 'orders-write' })],
      }),
    });
    renderHub(<ToolEditor toolId={TOOL_ID} onBack={vi.fn()} />, { codes: PUBLISHER, clients: { toolCatalogClient: toolClient, connectorCatalogClient: fakeConnectorClient(), approvalSettingsClient: fakeApprovalSettingsClient({ requireSecondPerson: false }) } });
    expect(await screen.findByTestId('tool-approved-by-you')).toHaveTextContent('Approved by you (a second person is not required in this tenant)');
    expect(screen.getByTestId('tool-checker-note')).toHaveTextContent('A second person is not required in this tenant');
  });

  it('shows no "Approved by you" while the rule is on', async () => {
    const toolClient = fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [toolVersion({ authoredBy: 'u1', publishedBy: 'u1' })] }) });
    mount(PUBLISHER, toolClient);
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(screen.queryByTestId('tool-approved-by-you')).toBeNull();
  });

  it('publishes the saved draft with its row version after confirming', async () => {
    const client = withDraft();
    mount(PUBLISHER, client);
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    await waitFor(() => expect(client.publishToolVersion).toHaveBeenCalledWith(TOOL_V2, '00000000000000B2'));
  });

  it('a publisher without tools.manage can publish the draft but not edit or save it', async () => {
    const client = withDraft();
    mount([VIEW, PERMISSIONS.toolsPublish], client);
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(screen.getByLabelText('Input schema (JSON)')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    await waitFor(() => expect(client.publishToolVersion).toHaveBeenCalledWith(TOOL_V2, '00000000000000B2'));
  });

  it('shows the maker-checker refusal as the server worded it, without Reload', async () => {
    const message = 'The author of this tool version cannot publish it: it writes or needs a credential scope, so a different person must publish it.';
    const client = withDraft();
    client.publishToolVersion.mockRejectedValue(new ApiError(message, 409, 'already-resolved'));
    mount(PUBLISHER, client);
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
  });

  it('409 changed since you looked offers Reload', async () => {
    const client = withDraft();
    client.publishToolVersion.mockRejectedValue(new ApiError('The version changed after it was reviewed; reload it, review the current content, and publish again.', 409, 'already-resolved'));
    mount(PUBLISHER, client);
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    expect(await screen.findByText(/changed since you looked at it/)).toBeInTheDocument();
    const before = client.getTool.mock.calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(client.getTool.mock.calls.length).toBe(before + 1));
  });
});

describe('ToolEditor: Changes data', () => {
  it('the publish confirmation says a second person must publish a Write tool', async () => {
    mount(PUBLISHER, withDraft());
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    expect(within(screen.getByRole('dialog')).getByText('This tool can change data in the target system, so a second person must publish it.')).toBeInTheDocument();
  });

  it('the publish confirmation has no such line for a read-only tool', async () => {
    const draft = toolVersion({ toolVersionId: TOOL_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, rowVersion: '00000000000000B2', sideEffect: 'ReadOnly' });
    const client = fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: { ...TOOL_SUMMARY, draftVersionId: TOOL_V2, latestVersionNumber: 2 }, versions: [toolVersion(), draft] }) });
    mount(PUBLISHER, client);
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/Publish version 2 of/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/second person must publish it/)).not.toBeInTheDocument();
  });
});

describe('ToolEditor: compare', () => {
  it('diffs the input schema and lists the changed fields, including the credential names', async () => {
    mount([VIEW], withDraft());
    const diff = await screen.findByLabelText('Input schema, version 1 to version 2');
    expect(within(diff).getByText('- {"type":"object","properties":{}}')).toBeInTheDocument();
    const fields = screen.getByRole('table', { name: 'Changed fields' });
    expect(within(fields).getByText('Changes data')).toBeInTheDocument();
    expect(within(fields).getByText('Credential scope name')).toBeInTheDocument();
    expect(within(fields).getByText('orders-write')).toBeInTheDocument();
  });
});

describe('ToolEditor: states', () => {
  it('shows a 403 as a permission note without Retry', async () => {
    mount([VIEW], fakeToolClient({ getTool: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    expect(await screen.findByText(/do not have permission to view this tool/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('falls back to a text box for the connector when the catalog cannot be read', async () => {
    const onBack = vi.fn();
    renderHub(<ToolEditor toolId={TOOL_ID} onBack={onBack} />, {
      codes: AUTHOR,
      clients: { toolCatalogClient: fakeToolClient(), connectorCatalogClient: fakeConnectorClient({ listConnectors: vi.fn().mockRejectedValue(new ApiError('x', 403, 'forbidden')) }) },
    });
    expect(await screen.findByText(/typed by hand/)).toBeInTheDocument();
    expect((screen.getByLabelText('Connector') as HTMLInputElement).value).toBe('HttpApi');
  });
});
