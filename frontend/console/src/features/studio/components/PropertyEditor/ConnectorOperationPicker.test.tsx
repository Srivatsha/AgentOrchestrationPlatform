/**
 * File: ConnectorOperationPicker.test.tsx
 * Added 2026-11-15 (build-connector-operations-catalog, Studio half). Component tests for the Toolkit Action node's
 * connector -> operation -> fields editor, mounted through NodePropertyEditor with the narrow operations client faked:
 * HttpApi `request` shows URL, method, body and credential scope as before; Planned connectors and operations are
 * disabled with the note; an Available operation (a made-up one) renders fields from its input schema and writes one
 * node property per schema property, with the schema read-only for what the form cannot render; loading, empty, error
 * and 403 states keep the stored values; and opening an existing HttpApi node with no operation key writes nothing.
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../api/errors';
import type { ConnectorOperation, ConnectorSummary } from '../../../api/IConnectorOperationsClient';
import { ClientProvider } from '../../../clients/ClientProvider';
import { CONNECTOR_SUMMARIES, OPERATIONS_BY_CONNECTOR, fakeOperationsClient } from '../../../test/agentHubFixtures';
import { buildToolkitHttpNodeType } from '../../domain/nodeTypes/toolkitHttpNodeType';
import type { GraphNode } from '../../domain/types';
import { NodePropertyEditor } from './NodePropertyEditor';

const definition = buildToolkitHttpNodeType(['HttpApi']);

/** A made-up connector with one Available operation whose schema has every simple type and two things the form cannot render. */
const DEMO: ConnectorSummary = { connectorType: 'Demo', displayName: 'Demo connector', version: '1.0.0', platformFeatures: [], totalOperations: 2, availableOperations: 1, plannedOperations: 1, engineType: 'Demo', source: 'Builtin' };
const OP_LOOKUP: ConnectorOperation = {
  connectorType: 'Demo',
  operationKey: 'lookup',
  displayName: 'Lookup',
  category: 'Reads',
  description: 'Looks a record up.',
  inputSchemaJson: JSON.stringify({
    type: 'object',
    required: ['recordId'],
    properties: {
      recordId: { type: 'string', description: 'The record to find.' },
      limit: { type: 'integer' },
      ratio: { type: 'number' },
      includeDeleted: { type: 'boolean' },
      mode: { type: 'string', enum: ['fast', 'full'] },
      filters: { type: 'object' },
      tags: { type: 'array' },
    },
  }),
  outputSchemaJson: '{}',
  sideEffect: 'Read',
  credentialScopeHint: null,
  risk: 'Normal',
  status: 'Available',
  minConnectorVersion: '1.0.0',
};
const OP_PLANNED_DEMO: ConnectorOperation = { ...OP_LOOKUP, operationKey: 'later', displayName: 'Later', inputSchemaJson: '{}', status: 'Planned' };

/** A client that also knows the made-up connector. */
function demoClient() {
  return fakeOperationsClient({
    listConnectorSummaries: vi.fn().mockResolvedValue([...CONNECTOR_SUMMARIES, DEMO]),
    listOperations: vi.fn().mockImplementation(async (type: string) => (type === 'Demo' ? [OP_LOOKUP, OP_PLANNED_DEMO] : (OPERATIONS_BY_CONNECTOR[type] ?? []))),
  });
}

/** Holds the node like the page does, so edits flow back into the editor. */
function Harness({ initial, onChange }: { initial: GraphNode; onChange: (key: string, value: string) => void }) {
  const [node, setNode] = useState(initial);
  return (
    <NodePropertyEditor
      node={node}
      definition={definition}
      isStart={false}
      onPropertyChange={(k, v) => {
        onChange(k, v);
        setNode((n) => ({ ...n, properties: { ...n.properties, [k]: v } }));
      }}
      onDisplayNameChange={() => {}}
      onSetAsStart={() => {}}
      onDelete={() => {}}
    />
  );
}

/** Mounts the editor with a client and a node. */
function mount(properties: Record<string, string>, client = demoClient()) {
  const onChange = vi.fn();
  render(
    <ClientProvider clients={{ connectorOperationsClient: client }}>
      <Harness initial={{ nodeId: 'n1', nodeType: 'toolkit.http', properties }} onChange={onChange} />
    </ClientProvider>,
  );
  return { onChange, client };
}

describe('Toolkit Action connector and operation editor', () => {
  it('HttpApi request shows URL, method, body and credential scope as before', async () => {
    mount({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'request', Url: 'https://x' });
    await waitFor(() => expect(screen.getByTestId('selected-operation')).toHaveTextContent('HTTP request'));
    expect(screen.getByLabelText(/URL/)).toHaveValue('https://x');
    expect(screen.getByLabelText('HTTP Method')).toBeInTheDocument();
    expect(screen.getByLabelText(/Request body/)).toBeInTheDocument();
    expect(screen.getByLabelText('Credential scope')).toBeInTheDocument();
    expect(screen.queryByTestId('operation-fields')).not.toBeInTheDocument();
  });

  it('disables Planned connectors and operations with the note and explains why', async () => {
    mount({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'request' });
    const connector = (await screen.findByLabelText('Connector')) as HTMLSelectElement;
    await waitFor(() => expect(within(connector).getByRole('option', { name: /Browser Automation/ })).toBeInTheDocument());
    const browser = within(connector).getByRole('option', { name: /Browser Automation/ }) as HTMLOptionElement;
    expect(browser.disabled).toBe(true);
    expect(browser.textContent).toContain('Planned: described only, cannot run yet');
    expect((within(connector).getByRole('option', { name: /Generic HTTP/ }) as HTMLOptionElement).disabled).toBe(false);
    expect(screen.getByText(/Planned connectors and operations are listed for reference and cannot be chosen/)).toBeInTheDocument();
  });

  it('shows a stored Planned connector with its operations disabled and the refusal code, without blanking stored values', async () => {
    mount({ ConnectorType: 'BrowserAutomation', ConnectorOperationKey: 'click', ScopeName: 'browse' });
    const operation = (await screen.findByLabelText('Operation')) as HTMLSelectElement;
    await waitFor(() => expect(within(operation).getByRole('option', { name: /Click/ })).toBeInTheDocument());
    expect((within(operation).getByRole('option', { name: /Click/ }) as HTMLOptionElement).disabled).toBe(true);
    expect(screen.getByText('CONNECTOR_NOT_AVAILABLE')).toBeInTheDocument();
    expect((screen.getByLabelText('Connector') as HTMLSelectElement).value).toBe('BrowserAutomation');
    expect(operation.value).toBe('click');
    expect(screen.queryByLabelText(/URL/)).not.toBeInTheDocument();
    expect(screen.getByLabelText('Credential scope')).toHaveValue('browse');
  });

  it('flags a Planned operation of a partly available connector', async () => {
    mount({ ConnectorType: 'Demo', ConnectorOperationKey: 'later' });
    await screen.findByText('OPERATION_NOT_AVAILABLE');
  });

  it('renders fields from an Available operation schema and stores one property per schema property', async () => {
    const { onChange } = mount({ ConnectorType: 'Demo', ConnectorOperationKey: 'lookup' });
    const fields = await screen.findByTestId('operation-fields');
    expect(within(fields).getByLabelText(/recordId/)).toBeInTheDocument();
    expect(screen.queryByLabelText(/URL/)).not.toBeInTheDocument();
    fireEvent.change(within(fields).getByLabelText(/recordId/), { target: { value: 'r-1' } });
    expect(onChange).toHaveBeenCalledWith('recordId', 'r-1');
    fireEvent.change(within(fields).getByLabelText('limit'), { target: { value: '5' } });
    expect(onChange).toHaveBeenCalledWith('limit', '5');
    expect((within(fields).getByLabelText('limit') as HTMLInputElement).type).toBe('number');
    expect((within(fields).getByLabelText('ratio') as HTMLInputElement).type).toBe('number');
    fireEvent.change(within(fields).getByLabelText('includeDeleted'), { target: { value: 'true' } });
    expect(onChange).toHaveBeenCalledWith('includeDeleted', 'true');
    fireEvent.change(within(fields).getByLabelText('mode'), { target: { value: 'full' } });
    expect(onChange).toHaveBeenCalledWith('mode', 'full');
    // What the form cannot render is named and the schema is shown read-only.
    expect(within(fields).getByText(/The form cannot render filters, tags/)).toBeInTheDocument();
    expect(within(fields).getByTestId('operation-input-schema')).toHaveTextContent('"filters"');
  });

  it('choosing HttpApi writes the connector and the request operation; choosing nothing else writes nothing', async () => {
    const { onChange } = mount({ ConnectorType: 'Demo', ConnectorOperationKey: 'lookup' });
    const connector = await screen.findByLabelText('Connector');
    await waitFor(() => expect(within(connector).getByRole('option', { name: /Generic HTTP/ })).toBeInTheDocument());
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.change(connector, { target: { value: 'HttpApi' } });
    expect(onChange).toHaveBeenCalledWith('ConnectorType', 'HttpApi');
    expect(onChange).toHaveBeenCalledWith('ConnectorOperationKey', 'request');
    await waitFor(() => expect(screen.getByLabelText(/URL/)).toBeInTheDocument());
  });

  it('opens an existing HttpApi node with no ConnectorType or operation key unchanged and does not rewrite it', async () => {
    const { onChange } = mount({ Url: 'https://orders.example.com', Method: 'POST', ScopeName: 'orders-read' });
    await waitFor(() => expect(screen.getByTestId('selected-operation')).toHaveTextContent('HTTP request'));
    expect((screen.getByLabelText('Connector') as HTMLSelectElement).value).toBe('HttpApi');
    expect((screen.getByLabelText('Operation') as HTMLSelectElement).value).toBe('request');
    expect(screen.getByLabelText(/URL/)).toHaveValue('https://orders.example.com');
    expect(screen.getByLabelText('HTTP Method')).toHaveValue('POST');
    expect(onChange).not.toHaveBeenCalled();
  });

  it('shows a loading state while the catalog is read', () => {
    mount({ ConnectorType: 'HttpApi' }, fakeOperationsClient({ listConnectorSummaries: vi.fn().mockReturnValue(new Promise(() => {})) }));
    expect(screen.getByText(/Loading the connector catalog/)).toBeInTheDocument();
  });

  it('keeps the stored values and shows the error and a retry when the catalog cannot be read', async () => {
    const client = fakeOperationsClient({ listConnectorSummaries: vi.fn().mockRejectedValue(new ApiError('Gateway down', 503, 'service-unavailable')) });
    const { onChange } = mount({ ConnectorType: 'BrowserAutomation', ConnectorOperationKey: 'click', Url: 'https://kept', ScopeName: 'browse' }, client);
    await screen.findByText('Gateway down');
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
    const connector = screen.getByLabelText('Connector') as HTMLSelectElement;
    expect(connector.value).toBe('BrowserAutomation');
    expect(connector.disabled).toBe(true);
    expect(screen.getByLabelText('Credential scope')).toHaveValue('browse');
    expect(onChange).not.toHaveBeenCalled();
  });

  it('shows a permission note on a 403 and keeps an HttpApi node editable with its stored values', async () => {
    const client = fakeOperationsClient({ listConnectorSummaries: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) });
    mount({ ConnectorType: 'HttpApi', Url: 'https://kept' }, client);
    await screen.findByText(/You do not have permission to view the connector catalog/);
    expect(screen.getByLabelText(/URL/)).toHaveValue('https://kept');
    expect((screen.getByLabelText('Connector') as HTMLSelectElement).value).toBe('HttpApi');
  });

  it('says so when a connector has no operations and when the stored operation is not in the catalog', async () => {
    const client = fakeOperationsClient({ listOperations: vi.fn().mockResolvedValue([]) });
    mount({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'gone' }, client);
    await screen.findByText('This connector has no operations in the catalog.');
    expect(screen.getByRole('option', { name: 'gone (not in the catalog)' })).toBeInTheDocument();
  });

  it('shows the operations error and 403 for the operation list without losing the stored key', async () => {
    const client = fakeOperationsClient({ listOperations: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) });
    mount({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'request' }, client);
    await screen.findByText(/You do not have permission to view this connector's operations/);
    expect((screen.getByLabelText('Operation') as HTMLSelectElement).value).toBe('request');
  });
});
