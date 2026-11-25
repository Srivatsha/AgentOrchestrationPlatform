/**
 * File: ToolEditor.operations.test.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). Component tests for the tool editor's connector operation
 * picker with the narrow clients faked: the picker appears after the connector; choosing an Available operation
 * pre-fills the input schema (without the platform-only `x-operationConfigSchema` keyword), the side effect and a
 * settings hint; Planned operations are listed but disabled with the reason; the chosen key is sent as
 * `connectorOperationKey`; a stored NULL key on an HttpApi tool shows the default `request`; and the server's
 * OPERATION_NOT_AVAILABLE refusal is worded plainly.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { TOOL_ID, TOOL_SUMMARY, fakeConnectorClient, fakeOperationsClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { ToolEditor } from './ToolEditor';

const AUTHOR = [PERMISSIONS.agentsView, PERMISSIONS.toolsManage];

/** The two connectors the editor's connector list offers. */
const CONNECTORS = [
  { connectorType: 'HttpApi', displayName: 'Generic HTTP/REST API', version: '1.0.0', capabilities: [] },
  { connectorType: 'BrowserAutomation', displayName: 'Browser Automation', version: '1.0.0', capabilities: [] },
];

/**
 * Mounts the editor on the sample tool.
 * @param over The single version the tool has, and optional replacement clients.
 * @returns The fake clients, to assert on.
 */
function mountEditor(over: { version?: ReturnType<typeof toolVersion>; toolClient?: ReturnType<typeof fakeToolClient>; opsClient?: ReturnType<typeof fakeOperationsClient> } = {}) {
  const toolClient = over.toolClient ?? fakeToolClient();
  if (over.version) toolClient.getTool.mockResolvedValue({ tool: TOOL_SUMMARY, versions: [over.version] });
  const opsClient = over.opsClient ?? fakeOperationsClient();
  renderHub(<ToolEditor toolId={TOOL_ID} onBack={() => {}} />, {
    codes: AUTHOR,
    clients: { toolCatalogClient: toolClient, connectorCatalogClient: fakeConnectorClient({ listConnectors: vi.fn().mockResolvedValue(CONNECTORS) }), connectorOperationsClient: opsClient },
  });
  return { toolClient, opsClient };
}

describe('ToolEditor: operation picker', () => {
  it('shows the default request operation for an existing HttpApi tool with no stored key', async () => {
    mountEditor({ version: toolVersion({ connectorOperationKey: null, effectiveOperationKey: 'request', operationStatus: 'Available' }) });
    const select = (await screen.findByLabelText('Operation')) as HTMLSelectElement;
    await waitFor(() => expect(select.value).toBe('request'), { timeout: 5000 });
    expect(within(await screen.findByTestId('operation-summary')).getByText('Available')).toBeInTheDocument();
  });

  it('shows the default request even when the server sent no operation fields (an older tool)', async () => {
    mountEditor();
    const select = (await screen.findByLabelText('Operation')) as HTMLSelectElement;
    await waitFor(() => expect(select.value).toBe('request'), { timeout: 5000 });
  });

  it('lists Planned operations disabled with the reason', async () => {
    mountEditor({ version: toolVersion({ connectorType: 'BrowserAutomation', connectorOperationKey: null, effectiveOperationKey: null, operationStatus: null }) });
    expect(await screen.findByRole('option', { name: /Click \(click\) - Planned: cannot run yet/ })).toBeDisabled();
    expect(screen.getByRole('option', { name: /Type into \(type_into\) - Planned: cannot run yet/ })).toBeDisabled();
    expect(screen.getByText(/Planned operations are listed for reference and cannot be chosen/)).toBeInTheDocument();
  });

  it('blocks saving while a Planned operation is the one named, with the reason', async () => {
    const { toolClient } = mountEditor({ version: toolVersion({ connectorType: 'BrowserAutomation', connectorOperationKey: 'click', effectiveOperationKey: 'click', operationStatus: 'Planned' }) });
    const summary = await screen.findByTestId('operation-summary');
    expect(within(summary).getByText('Planned')).toBeInTheDocument();
    expect(within(summary).queryByRole('button', { name: /Fill schema/ })).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Input schema (JSON)'), { target: { value: '{"type":"object","properties":{"a":{}}}' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/is Planned: it is described only and cannot run yet/)).toBeInTheDocument();
    expect(toolClient.saveToolDraft).not.toHaveBeenCalled();
  });

  it('pre-fills the schema without the config keyword and sends the chosen key on save', async () => {
    const { toolClient } = mountEditor({ version: toolVersion({ connectorType: 'BrowserAutomation', connectorOperationKey: null }) });
    // The Connector select first renders as a disabled "Loading connectors" placeholder; wait for the real option.
    await screen.findByRole('option', { name: /Generic HTTP\/REST API/ });
    fireEvent.change(screen.getByLabelText('Connector'), { target: { value: 'HttpApi' } });
    const operation = (await screen.findByLabelText('Operation')) as HTMLSelectElement;
    await waitFor(() => expect(operation.value).toBe('request'), { timeout: 5000 });
    fireEvent.click(await screen.findByRole('button', { name: 'Fill schema from this operation' }));
    const schema = screen.getByLabelText('Input schema (JSON)') as HTMLTextAreaElement;
    expect(schema.value).toContain('"additionalProperties": true');
    expect(schema.value).not.toContain('x-operationConfigSchema');
    expect(screen.queryByLabelText('Side effect')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(toolClient.saveToolDraft).toHaveBeenCalled(), { timeout: 5000 });
    expect(toolClient.saveToolDraft.mock.calls[0][1]).toMatchObject({ connectorType: 'HttpApi', connectorOperationKey: 'request', sideEffect: 'Write' });
  });

  it('hints the pinned settings from x-operationConfigSchema and inserts a template on request', async () => {
    mountEditor({ version: toolVersion({ operationConfigJson: '{}' }) });
    fireEvent.click(await screen.findByRole('tab', { name: 'Settings' }));
    const hint = await screen.findByTestId('config-hint');
    expect(within(hint).getByText(/required: method, url/)).toBeInTheDocument();
    fireEvent.click(within(hint).getByRole('button', { name: 'Insert settings template' }));
    expect(JSON.parse((screen.getByLabelText('Operation settings (JSON)') as HTMLTextAreaElement).value)).toEqual({ method: 'GET', url: '' });
  });

  it('words the server OPERATION_NOT_AVAILABLE refusal plainly', async () => {
    const toolClient = fakeToolClient({ saveToolDraft: vi.fn().mockRejectedValue(new ApiError('The request is invalid.', 400, 'validation', 'OPERATION_NOT_AVAILABLE')) });
    mountEditor({ toolClient });
    fireEvent.change(await screen.findByLabelText('Input schema (JSON)'), { target: { value: '{"type":"object","properties":{"a":{}}}' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/is Planned: it is described only and the platform cannot run it yet/)).toBeInTheDocument();
  });

  it('words the server CONNECTOR_NOT_AVAILABLE refusal plainly', async () => {
    const toolClient = fakeToolClient({ saveToolDraft: vi.fn().mockRejectedValue(new ApiError('The request is invalid.', 400, 'validation', 'CONNECTOR_NOT_AVAILABLE')) });
    mountEditor({ toolClient });
    fireEvent.change(await screen.findByLabelText('Input schema (JSON)'), { target: { value: '{"type":"object","properties":{"a":{}}}' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/has no Available operation yet/)).toBeInTheDocument();
  });

  it('falls back to the connector default when the operation list cannot be read', async () => {
    mountEditor({ opsClient: fakeOperationsClient({ listOperations: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }) });
    expect(await screen.findByText(/operation list could not be read/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Operation')).not.toBeInTheDocument();
  });
});
